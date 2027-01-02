using Jellyfin.Plugin.Zooid.Services.Files;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>A converted file that is ready to be downloaded.</summary>
/// <param name="Path">Where the file is.</param>
/// <param name="Pieces">The hash of each of its pieces.</param>
public sealed record ConvertedFile(string Path, PieceList Pieces);
