using System;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// How much one Fill pool cache run may add, as a count of files and a size. 0 is no limit for either.
/// The first file of a run always fills, so a file bigger than the size limit is not left out for good.
/// </summary>
public sealed class PoolRunBudget
{
    private readonly int _maxFiles;
    private readonly long _maxBytes;

    /// <summary>
    /// Initializes a new instance of the <see cref="PoolRunBudget"/> class.
    /// </summary>
    /// <param name="maxFiles">The most files a run fills, or 0 for no limit.</param>
    /// <param name="maxGb">The most a run fills, in gigabytes, or 0 for no limit.</param>
    public PoolRunBudget(int maxFiles, int maxGb)
    {
        _maxFiles = Math.Max(0, maxFiles);
        _maxBytes = Math.Max(0, maxGb) * ByteSize.Gigabyte;
    }

    /// <summary>Gets how many files this run filled.</summary>
    public int Files { get; private set; }

    /// <summary>Gets how many bytes this run filled.</summary>
    public long Bytes { get; private set; }

    /// <summary>Whether the run may fill a file of <paramref name="size"/> bytes.</summary>
    /// <param name="size">The file's size.</param>
    /// <returns><c>true</c> when it fits what is left of the run.</returns>
    public bool Allows(long size)
    {
        if (_maxFiles > 0 && Files >= _maxFiles)
        {
            return false;
        }

        return _maxBytes == 0 || Files == 0 || Bytes + Math.Max(0, size) <= _maxBytes;
    }

    /// <summary>Counts a file the run filled.</summary>
    /// <param name="size">The file's size.</param>
    public void Count(long size)
    {
        Files++;
        Bytes += Math.Max(0, size);
    }
}
