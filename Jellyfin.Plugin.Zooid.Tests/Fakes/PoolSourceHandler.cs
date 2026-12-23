using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Api;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Files;

namespace Jellyfin.Plugin.Zooid.Tests.Fakes;

/// <summary>
/// Stands in for a source and a holder of one file: the source's piece list, file, link stream, and plays routes, and
/// the holder's holdings and pool file routes. It records every request, and each answer can be changed by the test.
/// </summary>
public sealed class PoolSourceHandler : HttpMessageHandler
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PoolSourceHandler"/> class for one file.
    /// </summary>
    /// <param name="data">The file's bytes.</param>
    public PoolSourceHandler(byte[] data)
    {
        Data = data;
        Pieces = PieceList.HashAsync(new System.IO.MemoryStream(data), CancellationToken.None).GetAwaiter().GetResult();
        Served = data;
        HolderData = data;
    }

    /// <summary>Gets the file's bytes.</summary>
    public byte[] Data { get; }

    /// <summary>Gets or sets the piece list the source answers, built from <see cref="Data"/>.</summary>
    public PieceList Pieces { get; set; }

    /// <summary>Gets or sets the permit the source sends with its piece list, which the holder asks for, or null to send none.</summary>
    public string? Permit { get; set; } = "1900000000.permit";

    /// <summary>Gets or sets a value indicating whether the source is still making its piece list, which answers 202.</summary>
    public bool PiecesPending { get; set; }

    /// <summary>Gets or sets a value indicating whether the piece list request runs out of time.</summary>
    public bool PiecesTimeOut { get; set; }

    /// <summary>Gets or sets a value indicating whether the first file request runs out of time.</summary>
    public bool FirstFileTimesOut { get; set; }

    /// <summary>Gets or sets the bytes the source's file route sends, which a test can make differ from the list.</summary>
    public byte[] Served { get; set; }

    /// <summary>Gets or sets how many bytes the first file answer sends before it ends early, or null for all of them.</summary>
    public int? CutFirstAfter { get; set; }

    /// <summary>Gets or sets the bytes the holder's pool file route sends.</summary>
    public byte[] HolderData { get; set; }

    /// <summary>Gets or sets the status the holder's pool file route answers with when it is not a success.</summary>
    public HttpStatusCode? HolderStatus { get; set; }

    /// <summary>Gets or sets the holdings the holder answers, or null for a 404.</summary>
    public PoolHoldings? Holdings { get; set; }

    /// <summary>Gets or sets the plays the source answers, by item ID.</summary>
    public Dictionary<string, int> Plays { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets every request, as method, host, path and query, and Range header.</summary>
    public List<(string Method, string Host, string Path, string? Range)> Requests { get; } = new();

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var range = request.Headers.Range?.ToString();
        Requests.Add((request.Method.Method, uri.Host, uri.PathAndQuery, range));
        var path = uri.AbsolutePath;
        if (path.StartsWith(SourceServerClient.PiecesPath, StringComparison.Ordinal))
        {
            if (PiecesTimeOut)
            {
                throw new TaskCanceledException("timed out", new TimeoutException());
            }

            if (PiecesPending)
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Pieces.ToBytes()) };
            answer.Headers.Add(ZooidContentController.FileIdHeader, Pieces.FileId);
            if (Permit is not null)
            {
                answer.Headers.Add(Jellyfin.Plugin.Zooid.Services.Connections.FilePermit.Header, Permit);
            }

            return answer;
        }

        if (path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal))
        {
            var first = Requests.Count(r => r.Path.StartsWith("/Zooid/Content/File/", StringComparison.Ordinal)) == 1;
            if (first && FirstFileTimesOut)
            {
                throw new TaskCanceledException("timed out", new TimeoutException());
            }

            var answer = Ranged(Served, request.Headers.Range, first ? CutFirstAfter : null);
            answer.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return answer;
        }

        if (path.StartsWith("/Zooid/Peer/Stream/", StringComparison.Ordinal))
        {
            return Ranged(Data, request.Headers.Range, null);
        }

        if (path.StartsWith(SourceServerClient.PoolFilePath, StringComparison.Ordinal))
        {
            if (Permit is null || !uri.Query.Contains("permit=" + Uri.EscapeDataString(Permit), StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            return HolderStatus is { } status ? new HttpResponseMessage(status) { Content = new StringContent("refused") } : Ranged(HolderData, request.Headers.Range, null);
        }

        if (path == SourceServerClient.PlaysPath)
        {
            var asked = JsonSerializer.Deserialize<PlaysRequest>(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))!;
            var plays = new PlaysAnswer();
            foreach (var id in asked.ItemIds.Where(Plays.ContainsKey))
            {
                plays.Plays[id] = Plays[id];
            }

            return Json(plays);
        }

        if (path == SourceServerClient.HoldingsPath)
        {
            return Holdings is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(Holdings);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    // Answers one range as a file route does, or the whole file with none, and can end the body early.
    private static HttpResponseMessage Ranged(byte[] data, RangeHeaderValue? range, int? cut)
    {
        var item = range?.Ranges.FirstOrDefault();
        var from = item?.From ?? 0;
        var to = Math.Min(data.Length - 1, item?.To ?? data.Length - 1);
        var length = (int)(to - from + 1);
        var sent = cut is { } most ? Math.Min(most, length) : length;
        var answer = new HttpResponseMessage(item is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(data, (int)from, sent)
        };
        answer.Content.Headers.ContentLength = length;
        if (item is not null)
        {
            answer.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, data.Length);
        }

        return answer;
    }
}
