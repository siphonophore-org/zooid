using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Utilities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Utilities;

/// <summary>
/// A failed file read or write stays an IO error while it carries its words as kept text.
/// </summary>
public sealed class ReasonIOExceptionTests
{
    /// <summary>
    /// The error is an IOException with the reason and the English message, and keeps its inner error.
    /// True: every caller that handles a failed file still catches it, and a row reads the reason translated.
    /// False: a file failure would escape its handler, or show only in English.
    /// </summary>
    [Fact]
    public void Constructor_KeepsTheReason()
    {
        var inner = new TimeoutException();
        var error = new ReasonIOException("PoolSourceShort", inner, 4, 8);

        Assert.IsAssignableFrom<IOException>(error);
        Assert.Same(inner, error.InnerException);
        Assert.True(ReasonText.Is(error.Reason, "PoolSourceShort"));
        Assert.Equal("The source sent 4 of 8 bytes.", error.Message);
        Assert.Equal("Something went wrong. See the server log.", new ReasonIOException().Message);
    }
}
