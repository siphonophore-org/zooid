using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// Content files in meshes of three and four servers settle without loops or resurrection.
/// </summary>
[Collection(QueueStateCollection.Name)]
public sealed class RingKindsTests : IDisposable
{
    private readonly List<RingNetwork> _nets = new();

    public RingKindsTests() => LoopBreaker.Reset();

    public static TheoryData<string, string> MeshOrders
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var t in new[] { "mesh3", "mesh4" })
            {
                foreach (var o in new[] { "fifo", "lifo", "3", "8", "21" })
                {
                    data.Add(t, o);
                }
            }

            return data;
        }
    }

    public void Dispose()
    {
        foreach (var net in _nets)
        {
            net.Dispose();
        }
    }

    private RingNetwork Net(string topology)
    {
        var net = RingNetwork.Build(topology);
        _nets.Add(net);
        return net;
    }

    private static int Links(RingNetwork net) => net.Servers.Sum(s => s.Config.Configuration.Servers.Count(e => e.Pushes));

    // ---------------------------------------------------------------- content

    /// <summary>
    /// A new file reaches every server, and a copy is never announced, so only its author's hints go out.
    /// True: one hint per peer of the author.
    /// False: copies are re-announced and offered back to the author.
    /// </summary>
    [Theory]
    [MemberData(nameof(MeshOrders))]
    public void Content_NewFile_ReachesAll_CopiesAreNotAnnounced(string topology, string order)
    {
        var net = Net(topology);
        var path = net.AddFile("A", "new.mkv");

        var delivered = net.DeliverAll(order);

        Assert.Equal(net.Servers.Count - 1, delivered);
        Assert.All(net.Servers, s => Assert.Contains(path, s.Files));
        Assert.Equal(0, net.DeliverAll());
    }

    /// <summary>
    /// The author removes a file. Its copies follow, each copy announces its removal once, and nothing brings the file back.
    /// True: no server holds the file, and the number of hints is bounded by one per link.
    /// False: removals echo forever, or a copy is offered back and the file returns.
    /// </summary>
    [Theory]
    [MemberData(nameof(MeshOrders))]
    public void Content_AuthorRemovesTheFile_CopiesFollow_AndItDoesNotReturn(string topology, string order)
    {
        var net = Net(topology);
        var path = net.AddFile("A", "gone.mkv");
        net.DeliverAll(order);

        net.RemoveFile("A", path);
        var delivered = net.DeliverAll(order);

        Assert.All(net.Servers, s => Assert.DoesNotContain(path, s.Files));
        Assert.True(delivered <= Links(net), $"{delivered} hints for {Links(net)} links");
        Assert.Equal(0, net.DeliverAll());
    }

    /// <summary>
    /// A server removes its own copy. The removal is announced, but no other server holds a copy from it, so nothing else changes.
    /// True: the author and the other copies keep the file.
    /// False: removing one copy removes the file everywhere.
    /// </summary>
    [Theory]
    [MemberData(nameof(MeshOrders))]
    public void Content_ACopyIsRemoved_OthersKeepTheFile(string topology, string order)
    {
        var net = Net(topology);
        var path = net.AddFile("A", "kept.mkv");
        net.DeliverAll(order);

        net.RemoveFile("C", path);
        var delivered = net.DeliverAll(order);

        Assert.Equal(net.Servers.Count - 1, delivered);
        Assert.All(net.Servers.Where(s => s.Name != "C"), s => Assert.Contains(path, s.Files));
        Assert.Equal(0, net.DeliverAll());
    }
}
