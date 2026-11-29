using System;
using Jellyfin.Plugin.Zooid.Utilities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Utilities;

/// <summary>
/// A reason exception carries its words as kept text, with US English as its message for the server log.
/// </summary>
public sealed class ReasonExceptionTests
{
    /// <summary>
    /// The key and values become the reason, and the message is their US English words.
    /// True: a row reads the reason translated and the log reads English.
    /// False: the row would show English only, or the log a raw key.
    /// </summary>
    [Fact]
    public void Constructor_KeyAndValues_KeepsTheReason()
    {
        var error = new ReasonException("RowCopyNotArrived", "Film.mkv");

        Assert.True(ReasonText.Is(error.Reason, "RowCopyNotArrived"));
        Assert.Equal("The copy of Film.mkv did not arrive, so the link stays.", error.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(error);
    }

    /// <summary>
    /// The inner error is kept, and the bare form says something went wrong.
    /// True: the log keeps the cause, and a bare error still reads as a sentence.
    /// False: the cause would be lost, or a bare error would be empty.
    /// </summary>
    [Fact]
    public void Constructor_InnerAndBare()
    {
        var inner = new TimeoutException();

        Assert.Same(inner, new ReasonException("RowNoSpace", inner).InnerException);
        Assert.Same(inner, new ReasonException("RowNoSpaceOn", inner, "/media").InnerException);
        Assert.Equal("Not enough free space.", new ReasonException("RowNoSpace").Message);
        Assert.Equal("Something went wrong. See the server log.", new ReasonException().Message);
    }

    /// <summary>
    /// An error built from kept text keeps it whole.
    /// True: several reasons joined reach the row together.
    /// False: a joined reason would be read as a key.
    /// </summary>
    [Fact]
    public void FromReason_KeepsTheText()
    {
        var joined = ReasonText.Join(new[] { ReasonText.Of("RowNoSpace"), ReasonText.Of("RowDeleteFailed") });

        var error = ReasonException.FromReason(joined);

        Assert.Equal(joined, error.Reason);
        Assert.Equal("Not enough free space. The file could not be deleted.", error.Message);
        Assert.Throws<ArgumentNullException>(() => ReasonException.FromReason(null!));
    }
}
