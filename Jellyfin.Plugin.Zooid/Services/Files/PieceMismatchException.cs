using System.IO;

namespace Jellyfin.Plugin.Zooid.Services.Files;

/// <summary>
/// Thrown when a piece that arrived does not match its piece list, so the server that sent it is not trusted for the rest of the read.
/// </summary>
public sealed class PieceMismatchException : IOException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PieceMismatchException"/> class for one piece.
    /// </summary>
    /// <param name="index">The piece that did not match.</param>
    public PieceMismatchException(int index)
        : base($"Piece {index} did not match its piece list.")
    {
        Index = index;
    }

    /// <summary>Gets the piece that did not match.</summary>
    public int Index { get; }
}
