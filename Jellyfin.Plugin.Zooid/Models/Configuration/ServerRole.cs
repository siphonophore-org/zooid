using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// What a server is for. It travels between servers by name.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServerRole
{
    /// <summary>Has users, plays, and syncs.</summary>
    Server = 0,

    /// <summary>Has no users. Stores files and ships them.</summary>
    Depot = 1
}
