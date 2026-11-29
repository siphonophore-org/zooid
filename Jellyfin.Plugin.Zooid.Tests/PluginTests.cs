using System;
using System.IO;
using System.Xml;
using System.Xml.Serialization;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests;

/// <summary>
/// Loading the saved settings file must survive an element this build does not know.
/// </summary>
public class PluginTests
{
    /// <summary>
    /// A file holding an element this build does not know loads, the same way Jellyfin loads plugin
    /// configuration (a plain XmlSerializer over an XmlReader), with every other value intact.
    /// True: a file a later build wrote still opens here.
    /// False: the saved settings fail to load and the plugin starts from defaults.
    /// </summary>
    [Fact]
    public void SavedFile_WithUnknownElement_StillLoads()
    {
        var xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <PluginConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <MinimumFreeDiskSpaceGb>25</MinimumFreeDiskSpaceGb>
              <UnknownSetting>2026-10-01T12:00:00Z</UnknownSetting>
              <EnableRecyclingBin>true</EnableRecyclingBin>
            </PluginConfiguration>
            """;

        using var reader = XmlReader.Create(new StringReader(xml));
        var config = (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(reader)!;

        Assert.Equal(25, config.MinimumFreeDiskSpaceGb);
        Assert.True(config.EnableRecyclingBin);
    }
}
