namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// How much room one of a split's paths has, after the space held for downloads still running.
/// </summary>
/// <param name="Path">The path.</param>
/// <param name="TotalBytes">The disk's size.</param>
/// <param name="FreeBytes">The disk's free space, less the minimum to keep free and the space held for running downloads.</param>
public sealed record PathRoom(string Path, long TotalBytes, long FreeBytes)
{
    /// <summary>Gets how full the path is, from 0 to 1.</summary>
    public double Fullness => TotalBytes <= 0 ? 1 : 1 - ((double)System.Math.Max(0, FreeBytes) / TotalBytes);
}
