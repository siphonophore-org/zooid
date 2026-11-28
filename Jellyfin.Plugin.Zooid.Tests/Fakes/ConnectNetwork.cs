using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Connections;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// A network of simulated servers for connection tests. Joins go straight to the node named in the address,
/// and signed calls pass through each node's real signer and verifier.
/// </summary>
public sealed class ConnectNetwork : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "zooid-connect-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, ConnectNode> _nodes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectNetwork"/> class.
    /// </summary>
    public ConnectNetwork()
    {
        Transport = new Joins(this);
    }

    /// <summary>Gets the clock every node shares.</summary>
    public ManualTimeProvider Clock { get; } = new();

    /// <summary>Gets the join transport every node shares.</summary>
    public IJoinTransport Transport { get; }

    /// <summary>Gets or sets a value indicating whether answers are changed after they are signed, as someone in the middle would.</summary>
    public bool TamperAnswers { get; set; }

    /// <summary>Gets the paths of every signed call, in order.</summary>
    public List<string> SignedCalls { get; } = new();

    /// <summary>
    /// Adds a node.
    /// </summary>
    /// <param name="name">The node's name.</param>
    /// <returns>The node.</returns>
    public ConnectNode Add(string name)
    {
        var node = new ConnectNode(this, name, _folder);
        _nodes[new Uri(node.Url).Host] = node;
        return node;
    }

    /// <summary>
    /// Builds an HTTP client factory that signs calls as a node and delivers them to the addressed node.
    /// </summary>
    /// <param name="from">The calling node.</param>
    /// <returns>The factory.</returns>
    public IHttpClientFactory HttpFactoryFor(ConnectNode from) => new Factory(this, () => from);

    /// <inheritdoc />
    public void Dispose()
    {
        if (System.IO.Directory.Exists(_folder))
        {
            System.IO.Directory.Delete(_folder, true);
        }
    }

    private ConnectNode? NodeAt(string url) => _nodes.GetValueOrDefault(new Uri(url).Host);

    private sealed class Joins : IJoinTransport
    {
        private readonly ConnectNetwork _network;

        public Joins(ConnectNetwork network) => _network = network;

        public Task<(int Status, JoinAnswer? Answer)> SendAsync(string url, bool allowPrivateNetwork, JoinRequest request, CancellationToken cancellationToken)
        {
            var node = _network.NodeAt(url);
            if (node is null)
            {
                return Task.FromResult<(int, JoinAnswer?)>((503, null));
            }

            var outcome = node.Joins.Answer(request);
            return Task.FromResult((outcome.Status, outcome.Answer));
        }

        public Task<int> SendTicketJoinAsync(string url, bool allowPrivateNetwork, TicketJoin join, CancellationToken cancellationToken)
        {
            var node = _network.NodeAt(url);
            return Task.FromResult(node is null ? 503 : node.Introductions.AnswerTicketJoin(join) ? 200 : 403);
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        private readonly ConnectNetwork _network;
        private readonly Func<ConnectNode> _from;

        public Factory(ConnectNetwork network, Func<ConnectNode> from)
        {
            _network = network;
            _from = from;
        }

        public HttpClient CreateClient(string name) =>
            new(new ZooidSigningHandler(() => _from().Signer) { InnerHandler = new Deliver(_network) });
    }

    private sealed class Deliver : HttpMessageHandler
    {
        private readonly ConnectNetwork _network;

        public Deliver(ConnectNetwork network) => _network = network;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var node = _network.NodeAt(request.RequestUri!.ToString());
            if (node is null)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            var body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            string H(string name) => request.Headers.TryGetValues(name, out var v) ? v.First() : string.Empty;
            var parts = new SignedRequestParts(
                request.Method.Method,
                request.RequestUri.AbsolutePath,
                request.RequestUri.Query,
                request.Headers.Range?.ToString(),
                RequestSignature.BodyHash(body),
                H(RequestSignature.FromHeader),
                H(RequestSignature.ToHeader),
                int.Parse(H(RequestSignature.CounterHeader), CultureInfo.InvariantCulture),
                H(RequestSignature.NonceHeader),
                long.Parse(H(RequestSignature.TimeHeader), CultureInfo.InvariantCulture));
            var check = node.Verifier.Check(parts, H(RequestSignature.SignatureHeader), IPAddress.Loopback);
            if (!check.Passed)
            {
                return new HttpResponseMessage((HttpStatusCode)check.Status);
            }

            _network.SignedCalls.Add(request.RequestUri.AbsolutePath);
            var answer = await RouteAsync(node, check.Connection!.ServerId, request.RequestUri.AbsolutePath, body, cancellationToken).ConfigureAwait(false);
            var answerBody = await answer.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var connection = check.Connection;
            var key = node.Keys.Get(connection.ServerId, connection.ExchangePublicKey, connection.Counter, PairKeys.Requests)!;
            var now = _network.Clock.GetUtcNow().ToUnixTimeSeconds();
            var parts2 = new SignedAnswerParts((int)answer.StatusCode, RequestSignature.BodyHash(answerBody), node.ServerId, connection.ServerId, parts.Nonce, now);
            answer.Headers.TryAddWithoutValidation(RequestSignature.TimeHeader, now.ToString(CultureInfo.InvariantCulture));
            answer.Headers.TryAddWithoutValidation(RequestSignature.SignatureHeader, RequestSignature.Sign(key, RequestSignature.CanonicalAnswer(parts2)));
            if (_network.TamperAnswers)
            {
                answer.Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("{\"changed\":true}"));
                answer.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            }

            return answer;
        }

        // Jellyfin writes enums as their names, so the answers here do too.
        private static readonly System.Text.Json.JsonSerializerOptions JellyfinJson = new(System.Text.Json.JsonSerializerOptions.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };

        private static async Task<HttpResponseMessage> RouteAsync(ConnectNode node, string from, string path, byte[] body, CancellationToken cancellationToken)
        {
            switch (path)
            {
                case IntroductionService.AskPath:
                    var ask = System.Text.Json.JsonSerializer.Deserialize<IntroduceAsk>(body, System.Text.Json.JsonSerializerOptions.Web)!;
                    var message = node.Introductions.AnswerAsk(from, ask);
                    return message is null ? new HttpResponseMessage(HttpStatusCode.Accepted) : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(message, options: JellyfinJson) };
                case IntroductionService.TicketPath:
                    await node.Introductions.CarryAsync(from, System.Text.Json.JsonSerializer.Deserialize<IntroductionMessage>(body, System.Text.Json.JsonSerializerOptions.Web), cancellationToken).ConfigureAwait(false);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                case IntroductionService.IntroducePath:
                    var ok = await node.Introductions.ReceiveAsync(from, System.Text.Json.JsonSerializer.Deserialize<IntroductionMessage>(body, System.Text.Json.JsonSerializerOptions.Web)!, cancellationToken).ConfigureAwait(false);
                    return new HttpResponseMessage(ok ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
                default:
                    return new HttpResponseMessage(HttpStatusCode.OK);
            }
        }
    }
}
