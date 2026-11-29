using Jellyfin.Plugin.Zooid.Models.Queue;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>The outcome of one inbound apply, with the reason when it did not simply apply.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Code">The code the origin is told.</param>
/// <param name="Reason">Why, for everything but a plain apply.</param>
/// <param name="ParkKey">The key a parked hint waits under.</param>
public readonly record struct HintApplyResult(HintApplyOutcome Outcome, HintCode Code, string? Reason, string? ParkKey = null)
{
    /// <summary>Gets the result of a plain apply.</summary>
    public static HintApplyResult Applied => new(HintApplyOutcome.Applied, HintCode.Applied, null);

    /// <summary>Gets the result of an apply that had nothing to write.</summary>
    public static HintApplyResult Unchanged => new(HintApplyOutcome.Unchanged, HintCode.Unchanged, null);

    /// <summary>Builds a result for a value this server keeps, where nothing was written.</summary>
    /// <param name="code">The code the origin is told.</param>
    /// <param name="reason">Why the local value is kept.</param>
    /// <returns>The result.</returns>
    public static HintApplyResult Kept(HintCode code, string reason) => new(HintApplyOutcome.Unchanged, code, reason);

    /// <summary>Builds a dropped result.</summary>
    /// <param name="code">The code the origin is told.</param>
    /// <param name="reason">Why the hint cannot apply here.</param>
    /// <returns>The result.</returns>
    public static HintApplyResult Dropped(HintCode code, string reason) => new(HintApplyOutcome.Dropped, code, reason);

    /// <summary>Builds a retry result.</summary>
    /// <param name="reason">What failed and may pass later.</param>
    /// <returns>The result.</returns>
    public static HintApplyResult RetryLater(string reason) => new(HintApplyOutcome.Retry, HintCode.Queued, reason);

    /// <summary>Builds a parked result.</summary>
    /// <param name="parkKey">The key the hint waits under.</param>
    /// <param name="reason">What the hint is waiting for.</param>
    /// <returns>The result.</returns>
    public static HintApplyResult Park(string parkKey, string reason) => new(HintApplyOutcome.Parked, HintCode.NoLocalItem, reason, ParkKey: parkKey);
}
