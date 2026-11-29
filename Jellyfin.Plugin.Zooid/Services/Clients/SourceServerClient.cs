using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Sdk.Generated.Models;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Calls one connected server's Zooid routes. Every request is signed for the connection by the handlers of the
/// <see cref="HttpClient"/>, which belongs to the factory that made it and is never disposed here.
/// </summary>
public partial class SourceServerClient : IDisposable
{
    /// <summary>
    /// The named <see cref="HttpClient"/> for server entries that allow private network addresses.
    /// </summary>
    public const string HttpClientName = "ZooidSource";

    /// <summary>
    /// The named <see cref="HttpClient"/> for server entries that disallow private network addresses. Its
    /// handler checks every address a name resolves to at connect time.
    /// </summary>
    public const string PublicHttpClientName = "ZooidSourcePublic";

    /// <summary>How long another server may take to start its answer, every retry included.</summary>
    public static readonly TimeSpan AnswerLimit = TimeSpan.FromMinutes(5);

    private readonly ILogger<SourceServerClient> _logger;
    private readonly string _serverUrl;
    private readonly string _pluginVersion;
    private readonly HttpClient _httpClient;
    private volatile bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SourceServerClient"/> class.
    /// </summary>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="httpClient">Sends and signs every request. The caller owns it.</param>
    /// <param name="serverUrl">The Server URL of the connected server.</param>
    /// <param name="pluginVersion">The plugin version, sent with peer requests.</param>
    public SourceServerClient(
        ILogger<SourceServerClient> logger,
        HttpClient httpClient,
        string serverUrl,
        string pluginVersion)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(serverUrl);

        _logger = logger;
        _serverUrl = serverUrl.TrimEnd('/');
        _pluginVersion = pluginVersion ?? string.Empty;
        _httpClient = httpClient;
    }

    /// <summary>
    /// Gets the base address this client calls.
    /// </summary>
    public string ServerUrl => _serverUrl;

    /// <summary>
    /// Asks the connected server who it is.
    /// </summary>
    /// <param name="cancellationToken">Cancels the test.</param>
    /// <returns>The outcome, with the server's ID on success, and its message in US English.</returns>
    public Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken = default)
        => TestConnectionAsync(null, cancellationToken);

    /// <summary>
    /// Asks the connected server who it is, with the message in a language.
    /// </summary>
    /// <param name="language">The language of the message, or <c>null</c> for US English.</param>
    /// <param name="cancellationToken">Cancels the test.</param>
    /// <returns>The outcome, with the server's ID on success.</returns>
    public async Task<ConnectionTestResult> TestConnectionAsync(string? language, CancellationToken cancellationToken)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var capabilities = await GetPeerCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
            if (capabilities is null)
            {
                var missing = StolonTranslations.Get(TranslationKeys.AccessNotInstalled, language);
                return new ConnectionTestResult { Success = false, ErrorMessage = missing, Message = missing };
            }

            return new ConnectionTestResult
            {
                Success = true,
                ServerId = capabilities.ServerId,
                Message = StolonTranslations.Get(TranslationKeys.MessageConnectionOk, language)
            };
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            var errorMsg = StolonTranslations.Get(TranslationKeys.ErrorConnectionTimedOutSlow, language);
            _logger.LogWarning("Connection to {Url} timed out", FormatUtilities.SanitizeForLog(_serverUrl));
            return new ConnectionTestResult { Success = false, ErrorMessage = errorMsg, Message = errorMsg };
        }
        catch (HttpRequestException ex)
        {
            var errorMsg = StolonTranslations.Format(TranslationKeys.ErrorHttp, language, ReasonText.Read(ReasonText.Of(ex), language));
            _logger.LogError(ex, "HTTP error connecting to {Url}", FormatUtilities.SanitizeForLog(_serverUrl));
            return new ConnectionTestResult { Success = false, ErrorMessage = errorMsg, Message = errorMsg };
        }
        // A cancelled test propagates, since a failed result would blame the connection.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var errorMsg = StolonTranslations.Format(TranslationKeys.ErrorConnectionFailed, language, ReasonText.Read(ReasonText.Of(ex), language));
            _logger.LogError(ex, "Failed to connect to {Url}", FormatUtilities.SanitizeForLog(_serverUrl));
            return new ConnectionTestResult { Success = false, ErrorMessage = errorMsg, Message = errorMsg };
        }
    }

    /// <summary>
    /// Lists the libraries the connected server offers this one.
    /// </summary>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>The libraries, or an empty list when they could not be read.</returns>
    public async Task<List<VirtualFolderInfo>> GetLibrariesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await CatalogLibrariesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to get libraries from {Url}", FormatUtilities.SanitizeForLog(_serverUrl));
            return new List<VirtualFolderInfo>();
        }
    }

    /// <summary>
    /// Disposes a request or response without letting a disposal fault hide the original outcome.
    /// </summary>
    private static void DisposeQuiet(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch (Exception)
        {
            // Runs in cleanup and cancellation callbacks, where no disposal fault may escape.
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Marks the client disposed. The <see cref="HttpClient"/> is left to the factory that owns it.
    /// </summary>
    /// <param name="disposing"><c>true</c> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
        }
    }

    /// <summary>
    /// Wraps a response body so closing the stream also releases its response and request. A cancelled
    /// read disposes the response, since a hung server can otherwise hold the read past cancellation.
    /// </summary>
    private sealed class ResponseDisposingStream : Stream
    {
        private readonly Stream _inner;
        private readonly HttpResponseMessage _response;
        private readonly HttpRequestMessage? _request;

        /// <summary>
        /// Initializes a new instance of the <see cref="ResponseDisposingStream"/> class.
        /// </summary>
        /// <param name="inner">The response body to read.</param>
        /// <param name="response">The response released with the stream.</param>
        /// <param name="request">The request released with the stream, when there is one.</param>
        public ResponseDisposingStream(Stream inner, HttpResponseMessage response, HttpRequestMessage? request = null)
        {
            _inner = inner;
            _response = response;
            _request = request;
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _response.Dispose();
                _request?.Dispose();
            }

            base.Dispose(disposing);
        }

        /// <inheritdoc />
        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
            _response.Dispose();
            _request?.Dispose();

            await base.DisposeAsync().ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override bool CanRead => _inner.CanRead;

        /// <inheritdoc />
        public override bool CanSeek => _inner.CanSeek;

        /// <inheritdoc />
        public override bool CanWrite => _inner.CanWrite;

        /// <inheritdoc />
        public override long Length => _inner.Length;

        /// <inheritdoc />
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        /// <inheritdoc />
        public override void Flush() => _inner.Flush();

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        /// <inheritdoc />
        public override void SetLength(long value) => _inner.SetLength(value);

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

        /// <inheritdoc />
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(static state => DisposeQuiet((HttpResponseMessage)state!), _response);
            return await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            using var registration = cancellationToken.Register(static state => DisposeQuiet((HttpResponseMessage)state!), _response);
            return await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
    }
}
