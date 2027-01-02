namespace Jellyfin.Plugin.Zooid.Models.Sources;

/// <summary>What a file is wanted for.</summary>
/// <param name="Streaming">Whether someone watches it now, so a busy or slow server is passed over.</param>
/// <param name="Converted">Whether this server wants the file converted. Converted copies count only then.</param>
/// <param name="Size">Which size wins when no server has or makes the wanted format.</param>
public sealed record SourceNeed(bool Streaming, bool Converted = false, SizePreference Size = SizePreference.Any);
