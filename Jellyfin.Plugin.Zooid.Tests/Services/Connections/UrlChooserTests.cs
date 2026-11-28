using System;
using System.Linq;
using System.Net.Http;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Connections;

/// <summary>
/// The URL chooser must try Server URL first, stick to what works, pass over failures, and never send a write twice.
/// </summary>
public class UrlChooserTests
{
    private static SourceServer Server() => new()
    {
        Url = "https://jf.example.com",
        AlternativeUrls = { new AlternativeUrl { Url = "http://10.66.1.1:8096", AllowPrivateNetwork = true } },
    };

    /// <summary>
    /// With nothing known, Server URL comes first.
    /// True: the main address is tried first.
    /// False: a backup would be used while the main one works.
    /// </summary>
    [Fact]
    public void Order_Fresh_ServerUrlFirst()
    {
        var order = new UrlChooser(new ManualTimeProvider()).Order(Server());

        Assert.Equal("https://jf.example.com", order[0].Url);
        Assert.True(order[1].AllowPrivate);
    }

    /// <summary>
    /// A failed URL goes last for a minute, then comes back.
    /// True: a dead primary is skipped, and retried later.
    /// False: every call would wait on a dead address.
    /// </summary>
    [Fact]
    public void Order_FailedUrl_PassedOverForAMinute()
    {
        var clock = new ManualTimeProvider();
        var chooser = new UrlChooser(clock);
        chooser.Failed("https://jf.example.com");

        Assert.Equal("http://10.66.1.1:8096", chooser.Order(Server())[0].Url);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal("https://jf.example.com", chooser.Order(Server())[0].Url);
    }

    /// <summary>
    /// A URL that works again is no longer passed over, so Server URL comes first once it answers.
    /// True: calls go back to the main address as soon as it works.
    /// False: calls would stay on a backup address after the main one came back.
    /// </summary>
    [Fact]
    public void Order_WorkedAgain_ServerUrlFirst()
    {
        var chooser = new UrlChooser(new ManualTimeProvider());
        var server = Server();
        chooser.Failed("https://jf.example.com");
        chooser.Worked("https://jf.example.com");

        Assert.Equal("https://jf.example.com", chooser.Order(server)[0].Url);
    }

    /// <summary>
    /// A write that reached the server never moves on after a timeout, unless it is safe to send twice.
    /// True: a POST is never sent twice.
    /// False: a hint or a play report could be applied twice.
    /// </summary>
    [Theory]
    [InlineData("POST", true, false, false)]
    [InlineData("POST", false, false, true)]
    [InlineData("POST", true, true, true)]
    [InlineData("GET", true, false, true)]
    public void MayMoveOn_Rules(string method, bool connected, bool idempotent, bool expected)
    {
        Assert.Equal(expected, UrlChooser.MayMoveOn(new HttpMethod(method), connected, idempotent));
    }

    /// <summary>
    /// Empty and repeated addresses are left out.
    /// True: a blank row in the list does nothing.
    /// False: a blank address would be called.
    /// </summary>
    [Fact]
    public void All_SkipsBlanksAndRepeats()
    {
        var server = Server();
        server.AlternativeUrls.Add(new AlternativeUrl { Url = " " });
        server.AlternativeUrls.Add(new AlternativeUrl { Url = "https://jf.example.com/" });

        Assert.Equal(2, UrlChooser.All(server).Select(u => u.Url).Distinct().Count());
    }
}
