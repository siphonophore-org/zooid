using System;
using System.Net;
using System.Net.Http;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Utilities;

/// <summary>
/// A failed call to another server, with words a person reads, kept as a translation key and its values so a row or a
/// page shows it in the reader's language. It stays an <see cref="HttpRequestException"/>, so every caller that tries
/// another address or again later still catches it. Its message is the US English words, for the server log.
/// </summary>
public class ReasonHttpException : HttpRequestException, IHasReason
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonHttpException"/> class, which says something went wrong.
    /// </summary>
    public ReasonHttpException()
        : this(TranslationKeys.ErrorSomethingWentWrong)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonHttpException"/> class from a translation key.
    /// </summary>
    /// <param name="key">The translation key.</param>
    public ReasonHttpException(string key)
        : this(key, (Exception?)null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonHttpException"/> class from a translation key, with the error
    /// that led to it.
    /// </summary>
    /// <param name="key">The translation key.</param>
    /// <param name="innerException">The error that led to this one.</param>
    public ReasonHttpException(string key, Exception? innerException)
        : this(key, innerException, Array.Empty<object?>())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonHttpException"/> class from a translation key and its values,
    /// with the error that led to it.
    /// </summary>
    /// <param name="key">The translation key.</param>
    /// <param name="innerException">The error that led to this one.</param>
    /// <param name="args">The values for the key's placeholders, in order.</param>
    public ReasonHttpException(string key, Exception? innerException, params object?[] args)
        : base(ReasonText.English(ReasonText.Of(key, args)), innerException)
    {
        Reason = ReasonText.Of(key, args);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReasonHttpException"/> class from a translation key and its values,
    /// with the status the other server answered.
    /// </summary>
    /// <param name="key">The translation key.</param>
    /// <param name="statusCode">The status the other server answered.</param>
    /// <param name="args">The values for the key's placeholders, in order.</param>
    public ReasonHttpException(string key, HttpStatusCode statusCode, params object?[] args)
        : base(ReasonText.English(ReasonText.Of(key, args)), null, statusCode)
    {
        Reason = ReasonText.Of(key, args);
    }

    /// <summary>Gets the kept text of the reason, for <see cref="ReasonText.Read"/>.</summary>
    public string Reason { get; }
}
