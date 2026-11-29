using System;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Utilities;

/// <summary>
/// An error Zooid raises with words a person reads, kept as a translation key and its values so a row or a page shows
/// it in the reader's language. Its message is the US English words, for the server log.
/// </summary>
public class ReasonException : InvalidOperationException, IHasReason
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonException"/> class, which says something went wrong.
    /// </summary>
    public ReasonException()
        : this(TranslationKeys.ErrorSomethingWentWrong)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonException"/> class from a translation key.
    /// </summary>
    /// <param name="key">The translation key.</param>
    public ReasonException(string key)
        : this(key, (Exception?)null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonException"/> class from a translation key, with the error that
    /// led to it.
    /// </summary>
    /// <param name="key">The translation key.</param>
    /// <param name="innerException">The error that led to this one.</param>
    public ReasonException(string key, Exception? innerException)
        : this(key, innerException, Array.Empty<object?>())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonException"/> class from a translation key and its values.
    /// </summary>
    /// <param name="key">The translation key.</param>
    /// <param name="args">The values for the key's placeholders, in order.</param>
    public ReasonException(string key, params object?[] args)
        : this(key, (Exception?)null, args)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonException"/> class from a translation key and its values,
    /// with the error that led to it.
    /// </summary>
    /// <param name="key">The translation key.</param>
    /// <param name="innerException">The error that led to this one.</param>
    /// <param name="args">The values for the key's placeholders, in order.</param>
    public ReasonException(string key, Exception? innerException, params object?[] args)
        : base(ReasonText.English(ReasonText.Of(key, args)), innerException)
    {
        Reason = ReasonText.Of(key, args);
    }

    // Carries kept text that is already built, such as several reasons joined.
    private ReasonException(string reason, bool kept)
        : base(ReasonText.English(reason))
    {
        _ = kept;
        Reason = reason;
    }

    /// <summary>Gets the kept text of the reason, for <see cref="ReasonText.Read"/>.</summary>
    public string Reason { get; }

    /// <summary>
    /// Builds the error from kept text that is already built, such as several reasons joined by <see cref="ReasonText.Join"/>.
    /// </summary>
    /// <param name="reason">The kept text.</param>
    /// <returns>The error.</returns>
    public static ReasonException FromReason(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        return new ReasonException(reason, true);
    }
}
