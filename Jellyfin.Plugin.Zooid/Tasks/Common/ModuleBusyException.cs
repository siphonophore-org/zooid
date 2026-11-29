using System;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tasks.Common;

/// <summary>
/// Thrown by a single row refresh or apply when the sync type's scheduled task holds it, so the caller can put the row off instead of waiting out the scan.
/// </summary>
public sealed class ModuleBusyException : Exception, IHasReason
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ModuleBusyException"/> class.
    /// </summary>
    public ModuleBusyException()
        : this(ReasonText.Of(TranslationKeys.TaskBusy))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModuleBusyException"/> class.
    /// </summary>
    /// <param name="message">Why the sync type is busy, as kept text or plain words.</param>
    public ModuleBusyException(string message)
        : this(message, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ModuleBusyException"/> class.
    /// </summary>
    /// <param name="message">Why the sync type is busy, as kept text or plain words.</param>
    /// <param name="innerException">The exception that led to this one.</param>
    public ModuleBusyException(string message, Exception? innerException)
        : base(ReasonText.English(message), innerException)
    {
        Reason = message ?? string.Empty;
    }

    /// <summary>Gets the kept text of the reason, for <see cref="ReasonText.Read"/>.</summary>
    public string Reason { get; }

    /// <summary>
    /// Builds the error for a task that holds its sync type.
    /// </summary>
    /// <param name="taskName">The task's name.</param>
    /// <returns>The error.</returns>
    public static ModuleBusyException Running(string taskName) => new(ReasonText.Of(TranslationKeys.TaskRunning, taskName));
}
