namespace Jellyfin.Plugin.Zooid.Models.ContentSync;

/// <summary>
/// Result of a sync state transition operation.
/// </summary>
/// <param name="Changed">Whether the row's state changed.</param>
/// <param name="Message">What happened, as kept text.</param>
public record TransitionResult(bool Changed, string? Message = null);
