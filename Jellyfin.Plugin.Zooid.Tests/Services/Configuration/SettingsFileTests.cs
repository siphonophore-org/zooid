using System;
using System.IO;
using System.Xml;
using System.Xml.Serialization;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Model.Serialization;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Configuration;

/// <summary>
/// The settings file is written whole or not at all, and reads back the way Jellyfin loads it at startup.
/// </summary>
public sealed class SettingsFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "zooid-settings-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, "Jellyfin.Plugin.Zooid.xml");

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>
    /// Settings holding a connection and a run failure kept as text in each reader's language save and load back whole.
    /// True: a restart after a failed scan keeps every connection.
    /// False: the file does not read, Jellyfin starts the plugin from defaults, and every connection is lost.
    /// </summary>
    [Fact]
    public void Save_WithKeptReason_LoadsBackWithConnections()
    {
        var serializer = new JellyfinXml();
        var config = new PluginConfiguration();
        config.Servers.Add(new SourceServer { Name = "Server B", Url = "http://b.test", Identity = new ConnectionIdentity { ServerId = "abc", Accepted = true } });
        config.LastRunFailures.Add(new SyncRunFailure { ModuleKey = "Metadata", Phase = "Refresh", Reason = ReasonText.Of("RunNoServerReachable") });

        SettingsFile.Save(serializer, config, FilePath);
        var back = (PluginConfiguration)serializer.DeserializeFromFile(typeof(PluginConfiguration), FilePath)!;

        Assert.Equal("abc", Assert.Single(back.Servers).Identity!.ServerId);
        Assert.True(ReasonText.Is(Assert.Single(back.LastRunFailures).Reason, "RunNoServerReachable"));
    }

    /// <summary>
    /// Settings that would not read back throw and leave the saved file as it was, with nothing left beside it.
    /// True: one bad value costs only that save.
    /// False: the next start finds an unreadable file and loses every setting.
    /// </summary>
    [Fact]
    public void Save_Unreadable_KeepsSavedFile()
    {
        var serializer = new JellyfinXml();
        var good = new PluginConfiguration();
        good.Servers.Add(new SourceServer { Name = "Server B", Identity = new ConnectionIdentity { ServerId = "abc" } });
        SettingsFile.Save(serializer, good, FilePath);
        var before = File.ReadAllText(FilePath);

        var bad = new PluginConfiguration();
        bad.LastRunFailures.Add(new SyncRunFailure { Reason = "a\u0001b" });

        Assert.Throws<IOException>(() => SettingsFile.Save(serializer, bad, FilePath));
        Assert.Equal(before, File.ReadAllText(FilePath));
        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
    }

    /// <summary>
    /// A first save makes the folder and leaves only the settings file.
    /// True: a new install saves its settings.
    /// False: the save throws for a missing folder or leaves its working file behind.
    /// </summary>
    [Fact]
    public void Save_NewFolder_WritesOnlyTheFile()
    {
        SettingsFile.Save(new JellyfinXml(), new PluginConfiguration(), FilePath);

        Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
    }

    /// <summary>
    /// A null serializer, settings, or path throws.
    /// True: a caller bug shows at once.
    /// False: a save would write nothing and report nothing.
    /// </summary>
    [Fact]
    public void Save_NullArgument_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => SettingsFile.Save(null!, new PluginConfiguration(), FilePath));
        Assert.Throws<ArgumentNullException>(() => SettingsFile.Save(new JellyfinXml(), null!, FilePath));
        Assert.ThrowsAny<ArgumentException>(() => SettingsFile.Save(new JellyfinXml(), new PluginConfiguration(), string.Empty));
    }

    // Writes and reads as Jellyfin's MyXmlSerializer does: an XmlTextWriter, which writes any character, and a plain XmlReader, which refuses those XML cannot hold.
    private sealed class JellyfinXml : IXmlSerializer
    {
        public object? DeserializeFromStream(Type type, Stream stream)
        {
            using var reader = XmlReader.Create(stream);
            return new XmlSerializer(type).Deserialize(reader);
        }

        public void SerializeToStream(object obj, Stream stream)
        {
            using var writer = new StreamWriter(stream, null, 4096, true);
            using var xml = new XmlTextWriter(writer) { Formatting = Formatting.Indented };
            new XmlSerializer(obj.GetType()).Serialize(xml, obj);
        }

        public void SerializeToFile(object obj, string file)
        {
            using var stream = new FileStream(file, FileMode.Create, FileAccess.Write);
            SerializeToStream(obj, stream);
        }

        public object? DeserializeFromFile(Type type, string file)
        {
            using var stream = File.OpenRead(file);
            return DeserializeFromStream(type, stream);
        }

        public object? DeserializeFromBytes(Type type, byte[] buffer)
        {
            using var stream = new MemoryStream(buffer);
            return DeserializeFromStream(type, stream);
        }
    }
}
