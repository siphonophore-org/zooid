namespace Jellyfin.Plugin.Zooid.Services.Files;

/// <summary>
/// A file's piece list as its source sent it, with the permit that lets this server read the file from a holder.
/// </summary>
/// <param name="List">The checked piece list.</param>
/// <param name="Permit">The source's permit, or null when it sent none.</param>
public sealed record SourcePieces(PieceList List, string? Permit);
