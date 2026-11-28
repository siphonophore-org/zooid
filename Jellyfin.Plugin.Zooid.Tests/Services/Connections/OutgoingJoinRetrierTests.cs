using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The join retrier tries waiting joins again every few minutes and stops cleanly with the server.
/// </summary>
public sealed class OutgoingJoinRetrierTests : IDisposable
{
    private readonly ConnectNetwork _network = new();

    /// <inheritdoc />
    public void Dispose() => _network.Dispose();

    /// <summary>
    /// The retrier needs the join service and a logger.
    /// True: a missing dependency shows at construction.
    /// False: the service would start and then fail on its first tick.
    /// </summary>
    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        var joins = _network.Add("a").Joins;

        Assert.Throws<ArgumentNullException>(() => new OutgoingJoinRetrier(null!, NullLogger<OutgoingJoinRetrier>.Instance));
        Assert.Throws<ArgumentNullException>(() => new OutgoingJoinRetrier(joins, null!));
    }

    /// <summary>
    /// Waiting joins are tried again every five minutes.
    /// True: a join finishes within minutes of the other admin accepting it.
    /// False: a changed interval would leave joins waiting long after they were accepted, or call far too often.
    /// </summary>
    [Fact]
    public void Every_IsFiveMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), OutgoingJoinRetrier.Every);
    }

    /// <summary>
    /// A retrier stopped before its first tick ends without an error.
    /// True: a server shutting down is not held up or made to log a failure.
    /// False: stopping would throw a cancellation out of the hosted service.
    /// </summary>
    [Fact]
    public async Task StopAsync_BeforeTheFirstTick_Ends()
    {
        using var retrier = new OutgoingJoinRetrier(_network.Add("a").Joins, NullLogger<OutgoingJoinRetrier>.Instance);
        await retrier.StartAsync(CancellationToken.None);

        await retrier.StopAsync(CancellationToken.None);

        Assert.True(retrier.ExecuteTask!.IsCompleted);
        Assert.False(retrier.ExecuteTask.IsFaulted);
    }
}
