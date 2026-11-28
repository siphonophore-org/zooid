using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Clients;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// Answers a request for a piece list with 202, as a source still hashing the file does, and passes every other request on.
/// It lets a download test check the bytes alone, without a piece list.
/// </summary>
public sealed class PiecesPendingHandler : DelegatingHandler
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PiecesPendingHandler"/> class.
    /// </summary>
    /// <param name="inner">The handler every other request goes to.</param>
    public PiecesPendingHandler(HttpMessageHandler inner)
        : base(inner)
    {
    }

    /// <summary>Gets how many piece lists were asked for.</summary>
    public int Asked { get; private set; }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.AbsolutePath.StartsWith(SourceServerClient.PiecesPath, System.StringComparison.Ordinal) == true)
        {
            Asked++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        }

        return base.SendAsync(request, cancellationToken);
    }
}
