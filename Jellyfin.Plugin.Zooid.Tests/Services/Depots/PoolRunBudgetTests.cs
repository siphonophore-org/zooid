using Jellyfin.Plugin.Zooid.Services.Depots;
using Siphonophore.Stolon;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// A run's budget must stop a Fill pool cache run at Files per run or Size per run, and never leave a large file out for good.
/// </summary>
public sealed class PoolRunBudgetTests
{
    /// <summary>
    /// The file count stops the run once it is reached.
    /// True: Files per run caps how many files one run adds.
    /// False: a run would fill more files than the setting allows.
    /// </summary>
    [Fact]
    public void Allows_StopsAtTheFileCount()
    {
        var budget = new PoolRunBudget(2, 0);

        budget.Count(1);
        var second = budget.Allows(1);
        budget.Count(1);

        Assert.True(second);
        Assert.False(budget.Allows(1));
    }

    /// <summary>
    /// The size stops a file that would pass it, after the first file of the run.
    /// True: Size per run caps what a run adds, and a file bigger than it still fills alone.
    /// False: a run would pass the size, or a large file would never fill.
    /// </summary>
    [Fact]
    public void Allows_StopsAtTheSizeAfterTheFirstFile()
    {
        var budget = new PoolRunBudget(0, 1);

        var first = budget.Allows(5 * ByteSize.Gigabyte);
        budget.Count(5 * ByteSize.Gigabyte);

        Assert.True(first);
        Assert.False(budget.Allows(1));
        Assert.Equal((1, 5 * ByteSize.Gigabyte), (budget.Files, budget.Bytes));
    }

    /// <summary>
    /// A size that fits what is left is allowed, to the byte.
    /// True: a run fills right up to Size per run.
    /// False: a run would stop one file short of its limit.
    /// </summary>
    [Fact]
    public void Allows_FitsToTheByte()
    {
        var budget = new PoolRunBudget(0, 1);
        budget.Count(ByteSize.Gigabyte - 10);

        Assert.True(budget.Allows(10));
        Assert.False(budget.Allows(11));
    }

    /// <summary>
    /// With both limits at 0 every file is allowed.
    /// True: 0 means no limit, as the settings say.
    /// False: a run with no limits set would fill nothing.
    /// </summary>
    [Fact]
    public void Allows_NoLimits_AllowsEverything()
    {
        var budget = new PoolRunBudget(0, 0);
        for (var i = 0; i < 1000; i++)
        {
            budget.Count(ByteSize.Gigabyte);
        }

        Assert.True(budget.Allows(ByteSize.Gigabyte));
    }
}
