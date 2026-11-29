using System.IO;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Files;

/// <summary>
/// Thrown when a piece that arrived does not match its piece list, so the server that sent it is not trusted for the rest of the read.
/// </summary>
public sealed class PieceMismatchException : IOException, IHasReason
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PieceMismatchException"/> class for one piece.
    /// </summary>
    /// <param name="index">The piece that did not match.</param>
    public PieceMismatchException(int index)
        : base(ReasonText.English(ReasonText.Of(TranslationKeys.PiecesMismatch, index)))
    {
        Index = index;
        Reason = ReasonText.Of(TranslationKeys.PiecesMismatch, index);
    }

    /// <summary>Gets the kept text of the reason, for <see cref="ReasonText.Read"/>.</summary>
    public string Reason { get; }

    /// <summary>Gets the piece that did not match.</summary>
    public int Index { get; }
}
