using System;
using System.IO;
using System.Xml;
using System.Xml.Serialization;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests;

/// <summary>
/// Loading the saved settings file must survive settings that were removed.
/// </summary>
public class PluginTests
{
    /// <summary>
    /// A file saved by a version that still wrote LastConnectionCheck loads, the same way Jellyfin
    /// loads plugin configuration (a plain XmlSerializer over an XmlReader), with every other value intact.
    /// True: removing the unused setting cannot break an upgrade.
    /// False: the saved settings fail to load and the plugin starts from defaults.
    /// </summary>
    [Fact]
    public void SavedFile_WithRemovedLastConnectionCheck_StillLoads()
    {
        var xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <PluginConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <MinimumFreeDiskSpaceGb>25</MinimumFreeDiskSpaceGb>
              <LastConnectionCheck>2026-10-01T12:00:00Z</LastConnectionCheck>
              <LastSyncStartTime>2026-10-02T12:00:00Z</LastSyncStartTime>
              <EnableRecyclingBin>true</EnableRecyclingBin>
            </PluginConfiguration>
            """;

        using var reader = XmlReader.Create(new StringReader(xml));
        var config = (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(reader)!;

        Assert.Equal(25, config.MinimumFreeDiskSpaceGb);
        Assert.True(config.EnableRecyclingBin);
        Assert.Equal(new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc), config.LastSyncStartTime!.Value.ToUniversalTime());
    }
}
