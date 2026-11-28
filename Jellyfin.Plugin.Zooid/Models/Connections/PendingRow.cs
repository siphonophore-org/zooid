namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// One join or introduction waiting on the admin.
/// </summary>
/// <param name="Kind">Join, IntroduceAsk, or Introduction.</param>
/// <param name="ServerId">The other server's ID.</param>
/// <param name="Fingerprint">Its fingerprint.</param>
/// <param name="Name">Its name.</param>
/// <param name="IntroducerName">The server that made the introduction, or empty for a join.</param>
/// <param name="IntroducerId">That server's ID, or empty.</param>
/// <param name="ArrivedUnix">When it arrived, in Unix seconds.</param>
/// <param name="Ignored">Whether the admin hid it.</param>
public sealed record PendingRow(string Kind, string ServerId, string Fingerprint, string Name, string IntroducerName, string IntroducerId, long ArrivedUnix, bool Ignored);
