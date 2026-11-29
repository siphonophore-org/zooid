using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Utilities;

/// <summary>
/// Text the server writes for everyone reads in the server's display language.
/// </summary>
public sealed class ServerWordingTests
{
    /// <summary>
    /// A key reads in the server's language, with its values filled.
    /// True: task names and the activity log follow the dashboard's language.
    /// False: they would show keys, or one language only.
    /// </summary>
    [Fact]
    public void GetAndFormat_ReadTheServersLanguage()
    {
        var (config, stub) = InterfaceStub.Create<IServerConfigurationManager>();
        stub.Answer("get_" + nameof(IServerConfigurationManager.Configuration), _ => new ServerConfiguration { UICulture = "en-US" });
        ServerWording.Use(config);

        Assert.Equal("en-US", ServerWording.Language);
        Assert.Equal("Sync content", ServerWording.Get("TaskSyncContent"));
        Assert.Equal("Sync content: 2 steps failed. See the server log.", ServerWording.Format("TaskStepsFailed", "Sync content", 2));
    }
}
