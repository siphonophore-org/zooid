using System;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Tasks.Common;

/// <summary>
/// Says a row cannot be applied yet and nothing failed, as when the source is still preparing its file.
/// The row stays queued with the reason, and its retries are not used up.
/// </summary>
public sealed class ApplyWaitingException : ReasonException
{
    /// <summary>Initializes a new instance of the <see cref="ApplyWaitingException"/> class.</summary>
    /// <param name="key">The translation key that says what the row waits for.</param>
    /// <param name="args">The values for the key's placeholders, in order.</param>
    public ApplyWaitingException(string key, params object?[] args)
        : base(key, args)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ApplyWaitingException"/> class.</summary>
    public ApplyWaitingException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ApplyWaitingException"/> class from a translation key.</summary>
    /// <param name="key">The translation key.</param>
    public ApplyWaitingException(string key)
        : base(key)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ApplyWaitingException"/> class from a translation key and the error that led to it.</summary>
    /// <param name="key">The translation key.</param>
    /// <param name="innerException">The error that led to this one.</param>
    public ApplyWaitingException(string key, Exception? innerException)
        : base(key, innerException)
    {
    }
}
