namespace Jellyfin.Plugin.Zooid.Utilities;

/// <summary>
/// An error that carries its words as kept text, so a row or a page reads it in the reader's language.
/// </summary>
public interface IHasReason
{
    /// <summary>Gets the kept text of the reason, for <see cref="ReasonText.Read"/>.</summary>
    string Reason { get; }
}
