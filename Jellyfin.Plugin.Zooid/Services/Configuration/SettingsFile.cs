using System;
using System.IO;
using System.Xml;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Zooid.Services.Configuration;

/// <summary>
/// Writes the settings file whole or not at all. Jellyfin starts a plugin from defaults when its file does not read,
/// and saves those defaults over it, so a file cut short by a shutdown or holding a character XML cannot read would lose every connection.
/// </summary>
public static class SettingsFile
{
    /// <summary>
    /// Writes the settings beside the file, reads them back, and only then puts them in its place.
    /// </summary>
    /// <param name="serializer">Jellyfin's XML serializer, the one that loads the file at startup.</param>
    /// <param name="settings">The settings to write.</param>
    /// <param name="path">The settings file.</param>
    /// <exception cref="IOException">The written settings do not read back, and the file is left as it was.</exception>
    public static void Save(IXmlSerializer serializer, object settings, string path)
    {
        ArgumentNullException.ThrowIfNull(serializer);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrEmpty(path);

        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        var temp = path + ".saving";
        serializer.SerializeToFile(settings, temp);
        try
        {
            serializer.DeserializeFromFile(settings.GetType(), temp);
        }
        catch (Exception ex) when (ex is InvalidOperationException or XmlException)
        {
            File.Delete(temp);
            throw new IOException("The settings did not read back once written, so the saved file was kept", ex);
        }

        File.Move(temp, path, overwrite: true);
    }
}
