namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One whole title a manager may place on its depots: every episode of a series or every version of a film.
/// </summary>
/// <param name="TitleId">The title's key.</param>
/// <param name="Bytes">The size of all its files.</param>
/// <param name="IsSeries">Whether it is a series, which swaps on the monthly limit instead of the daily one.</param>
/// <param name="New">How new it is, from 0 to 1.</param>
/// <param name="Watching">How much it is being watched, from 0 to 1.</param>
/// <param name="HeldElsewhere">How many depots this manager does not run already hold it.</param>
public sealed record PlanTitle(string TitleId, long Bytes, bool IsSeries, double New, double Watching, int HeldElsewhere);
