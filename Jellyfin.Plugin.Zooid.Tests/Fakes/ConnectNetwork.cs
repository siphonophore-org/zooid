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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Connections;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// A network of simulated servers for connection tests. Joins go straight to the node named in the address,
/// and signed calls pass through each node's real signer and signed route filter.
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

    /// <summary>Gets the names of the nodes that cannot be reached, whose calls fail to connect.</summary>
    public HashSet<string> Down { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets a value indicating whether answers are changed after they are signed, as someone in the middle would.</summary>
    public bool TamperAnswers { get; set; }

    /// <summary>Gets or sets what runs as a signed call reaches a node, before the node checks it. It may throw to fail the call.</summary>
    public Action<ConnectNode>? Delivering { get; set; }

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

    /// <summary>
    /// Builds an HTTP client that delivers calls to the addressed node with no signature.
    /// </summary>
    /// <returns>The client.</returns>
    public HttpClient UnsignedClient() => new(new Deliver(this));

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var node in _nodes.Values)
        {
            node.Dispose();
        }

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

            var outcome = node.Joins.Answer(request, allowPrivateNetwork);
            return Task.FromResult((outcome.Status, outcome.Answer));
        }

        public Task<int> SendTicketJoinAsync(string url, bool allowPrivateNetwork, TicketJoin join, CancellationToken cancellationToken)
        {
            var node = _network.NodeAt(url);
            return Task.FromResult(node is null ? 503 : node.Introductions.AnswerTicketJoin(join, allowPrivateNetwork) ? 200 : 403);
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
            if (node is not null && _network.Down.Contains(node.Name))
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "The node is down.");
            }

            if (node is null)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            _network.Delivering?.Invoke(node);
            var body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var http = new DefaultHttpContext();
            http.Request.Method = request.Method.Method;
            http.Request.Path = request.RequestUri.AbsolutePath;
            http.Request.QueryString = new QueryString(request.RequestUri.Query);
            http.Request.Body = new MemoryStream(body);
            http.Request.ContentLength = body.Length;
            http.Connection.RemoteIpAddress = IPAddress.Loopback;
            foreach (var header in request.Headers)
            {
                http.Request.Headers[header.Key] = header.Value.First();
            }

            var held = new MemoryStream();
            http.Response.Body = held;
            var action = new ActionContext(http, new RouteData(), new ActionDescriptor { EndpointMetadata = MetadataOf(request.RequestUri.AbsolutePath) });
            var executing = new ResourceExecutingContext(action, new List<IFilterMetadata>(), new List<IValueProviderFactory>());
            await node.Filter.OnResourceExecutionAsync(executing, async () =>
            {
                var from = ZooidSignedFilter.ConnectionOf(http)!.ServerId;
                using var routed = await RouteAsync(node, from, request.RequestUri.AbsolutePath, body, cancellationToken).ConfigureAwait(false);
                http.Response.StatusCode = (int)routed.StatusCode;
                var bytes = await routed.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                if (routed.Content.Headers.ContentType is { } type)
                {
                    http.Response.ContentType = type.ToString();
                }

                await http.Response.Body.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                return new ResourceExecutedContext(action, new List<IFilterMetadata>());
            }).ConfigureAwait(false);

            if (executing.Result is StatusCodeResult refused)
            {
                return new HttpResponseMessage((HttpStatusCode)refused.StatusCode);
            }

            var answer = new HttpResponseMessage((HttpStatusCode)http.Response.StatusCode) { Content = new ByteArrayContent(held.ToArray()) };
            if (http.Response.ContentType is { } contentType)
            {
                answer.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            foreach (var header in http.Response.Headers)
            {
                answer.Headers.TryAddWithoutValidation(header.Key, header.Value.ToString());
            }

            if (_network.TamperAnswers)
            {
                answer.Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("{\"changed\":true}"));
                answer.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            }

            return answer;
        }

        /// <summary>
        /// Gets the attributes of the route a path names, so the filter treats the disconnect route as the plugin does.
        /// </summary>
        private static List<object> MetadataOf(string path) =>
            string.Equals(path, DisconnectService.DisconnectPath, StringComparison.Ordinal)
                ? typeof(ConnectController).GetMethod(nameof(ConnectController.Disconnect))!.GetCustomAttributes(true).ToList()
                : new List<object>();

        private static async Task<HttpResponseMessage> RouteAsync(ConnectNode node, string from, string path, byte[] body, CancellationToken cancellationToken)
        {
            switch (path)
            {
                case IntroductionService.AskPath:
                    var ask = System.Text.Json.JsonSerializer.Deserialize<IntroduceAsk>(body, System.Text.Json.JsonSerializerOptions.Web)!;
                    var message = node.Introductions.AnswerAsk(from, ask);
                    return message is null ? new HttpResponseMessage(HttpStatusCode.Accepted) : new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(message) };
                case IntroductionService.TicketPath:
                    var carried = await node.Introductions.CarryAsync(from, System.Text.Json.JsonSerializer.Deserialize<IntroductionMessage>(body, System.Text.Json.JsonSerializerOptions.Web), cancellationToken).ConfigureAwait(false);
                    return new HttpResponseMessage(carried ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
                case IntroductionService.IntroducePath:
                    var ok = await node.Introductions.ReceiveAsync(from, System.Text.Json.JsonSerializer.Deserialize<IntroductionMessage>(body, System.Text.Json.JsonSerializerOptions.Web)!, cancellationToken).ConfigureAwait(false);
                    return new HttpResponseMessage(ok ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
                case DisconnectService.DisconnectPath:
                    return new HttpResponseMessage(node.Disconnects.Disconnected(from) ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
                default:
                    return new HttpResponseMessage(HttpStatusCode.OK);
            }
        }
    }
}
