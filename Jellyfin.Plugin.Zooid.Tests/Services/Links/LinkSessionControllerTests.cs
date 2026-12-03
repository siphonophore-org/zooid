using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Links;
using MediaBrowser.Model.Session;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// A link session's controller must say when the session has gone quiet, and take no commands from the source.
/// </summary>
public sealed class LinkSessionControllerTests
{
    private static readonly DateTime Reported = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// A session is active for ten minutes after its last report, to the tick.
    /// True: the dashboard shows a viewer as playing only while reports arrive.
    /// False: a viewer whose stop was lost would show as playing for ever, or drop out between two reports.
    /// </summary>
    /// <param name="secondsLater">How long after the last report.</param>
    /// <param name="expected">Whether the session is active.</param>
    [Theory]
    [InlineData(0, true)]
    [InlineData(599, true)]
    [InlineData(600, false)]
    public void ActiveAt_TenMinutesFromTheLastReport(int secondsLater, bool expected)
    {
        var controller = new LinkSessionController();
        controller.Touch(Reported);

        var active = controller.ActiveAt(Reported.AddSeconds(secondsLater));

        Assert.Equal(expected, active);
    }

    /// <summary>
    /// A session may be removed twenty minutes after its last report and not before.
    /// True: the dashboard sees the session idle before it is gone.
    /// False: a session would vanish while the dashboard still lists its device, or never be removed.
    /// </summary>
    /// <param name="secondsLater">How long after the last report.</param>
    /// <param name="expected">Whether the session may be removed.</param>
    [Theory]
    [InlineData(600, false)]
    [InlineData(1199, false)]
    [InlineData(1200, true)]
    public void RemovableAt_TwentyMinutesFromTheLastReport(int secondsLater, bool expected)
    {
        var controller = new LinkSessionController();
        controller.Touch(Reported);

        var removable = controller.RemovableAt(Reported.AddSeconds(secondsLater));

        Assert.Equal(expected, removable);
    }

    /// <summary>
    /// A new report moves the window.
    /// True: a session that keeps reporting never goes stale.
    /// False: a long film would be stopped ten minutes in.
    /// </summary>
    [Fact]
    public void Touch_LaterReport_RestartsTheWindow()
    {
        var controller = new LinkSessionController();
        controller.Touch(Reported);

        controller.Touch(Reported.AddMinutes(30));

        Assert.True(controller.ActiveAt(Reported.AddMinutes(39)));
        Assert.False(controller.RemovableAt(Reported.AddMinutes(49)));
    }

    /// <summary>
    /// The session offers no media control, and a command sent to it does nothing and does not throw.
    /// True: only the linking server controls its own viewers, and the source's dashboard shows no buttons.
    /// False: the source would show controls that reach nobody, or a command would throw into Jellyfin.
    /// </summary>
    [Fact]
    public async Task SendMessage_TakesNoCommands()
    {
        var controller = new LinkSessionController();

        var failure = await Record.ExceptionAsync(() => controller.SendMessage(SessionMessageType.Playstate, Guid.NewGuid(), new PlaystateRequest { Command = PlaystateCommand.Stop }, CancellationToken.None));

        Assert.Null(failure);
        Assert.False(controller.SupportsMediaControl);
    }
}
