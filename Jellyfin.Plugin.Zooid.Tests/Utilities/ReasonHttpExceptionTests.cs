using System;
using System.Net;
using System.Net.Http;
using Jellyfin.Plugin.Zooid.Utilities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Utilities;

/// <summary>
/// A failed call to another server stays an HTTP error while it carries its words as kept text.
/// </summary>
public sealed class ReasonHttpExceptionTests
{
    /// <summary>
    /// The error is an HttpRequestException with the status, the reason, and the English message.
    /// True: every caller that tries again still catches it, and a row reads the reason translated.
    /// False: a retry would miss it, or the status would be lost.
    /// </summary>
    [Fact]
    public void Constructor_Status_KeepsItAndTheReason()
    {
        var error = new ReasonHttpException("PeerAnsweredToNoBody", HttpStatusCode.BadGateway, 502, "holdings");

        Assert.IsAssignableFrom<HttpRequestException>(error);
        Assert.Equal(HttpStatusCode.BadGateway, error.StatusCode);
        Assert.True(ReasonText.Is(error.Reason, "PeerAnsweredToNoBody"));
        Assert.Equal("The other server answered 502 to the holdings request.", error.Message);
    }

    /// <summary>
    /// The inner error is kept, and the bare form says something went wrong.
    /// True: a timeout keeps its cause for the log.
    /// False: the cause would be lost.
    /// </summary>
    [Fact]
    public void Constructor_InnerAndBare()
    {
        var inner = new TimeoutException();

        Assert.Same(inner, new ReasonHttpException("ErrorNoAnswerInTime", inner).InnerException);
        Assert.Null(new ReasonHttpException("ErrorServerNoAddress").InnerException);
        Assert.Equal("Something went wrong. See the server log.", new ReasonHttpException().Message);
    }
}
