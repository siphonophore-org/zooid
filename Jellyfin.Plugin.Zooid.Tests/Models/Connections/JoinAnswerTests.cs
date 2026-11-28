using System.Text.Json;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Connections;

/// <summary>
/// A join answer must read back from the JSON Jellyfin writes, which names enums and uses Pascal case.
/// </summary>
public class JoinAnswerTests
{
    /// <summary>
    /// A role written as a name reads back, as the joining server reads it.
    /// True: a join to a depot finishes.
    /// False: every join would fail to read the host's answer.
    /// </summary>
    [Fact]
    public void Deserialize_JellyfinShape_ReadsRole()
    {
        var json = "{\"ServerId\":\"x\",\"Role\":\"Depot\",\"Urls\":[\"https://a.test\"]}";

        var answer = JsonSerializer.Deserialize<JoinAnswer>(json, JsonSerializerOptions.Web);

        Assert.Equal(ServerRole.Depot, answer!.Role);
        Assert.Equal("\"Depot\"", JsonSerializer.Serialize(ServerRole.Depot));
    }
}
