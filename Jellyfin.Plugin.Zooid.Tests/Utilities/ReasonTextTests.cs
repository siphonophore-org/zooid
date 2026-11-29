using System;
using System.IO;
using Jellyfin.Plugin.Zooid.Utilities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Utilities;

/// <summary>
/// Kept text holds a translation key and its values, and reads in each reader's language, while plain text reads as it is.
/// </summary>
public sealed class ReasonTextTests
{
    /// <summary>
    /// Kept text reads as the key's words with its values filled, and plain text reads as it is.
    /// True: a row's reason shows in words, with its values in place.
    /// False: a row would show its raw key, or plain text would be changed.
    /// </summary>
    [Fact]
    public void Read_KeptAndPlainText()
    {
        var kept = ReasonText.Of("LinkUnreachable", "Den");

        Assert.Equal("Den could not be reached.", ReasonText.English(kept));
        Assert.Equal("Den could not be reached.", ReasonText.Read(kept, "en-US"));
        Assert.Equal("words as they are", ReasonText.Read("words as they are", null));
        Assert.Null(ReasonText.Read(null, null));
    }

    /// <summary>
    /// A value that is itself kept text reads in the same language as the text around it.
    /// True: a reason built from another reads whole in one language.
    /// False: the inner reason would show as its raw key.
    /// </summary>
    [Fact]
    public void Read_NestedValue_ReadsToo()
    {
        var kept = ReasonText.Of("HintFileLeftOutcome", "Den", ReasonText.Of("SettleKept"));

        Assert.Equal("The file left Den. The copy here stays, since Removed files keeps it.", ReasonText.English(kept));
    }

    /// <summary>
    /// Is matches kept text by its key alone, and never plain text.
    /// True: a row's reason is recognised whatever language it is read in.
    /// False: a reason would be recognised only in US English, or plain text could pass as a key.
    /// </summary>
    [Fact]
    public void Is_MatchesTheKeyOnly()
    {
        Assert.True(ReasonText.Is(ReasonText.Of("RowNoRoom"), "RowNoRoom"));
        Assert.False(ReasonText.Is(ReasonText.Of("RowNoRoom"), "RowHidden"));
        Assert.False(ReasonText.Is("RowNoRoom", "RowNoRoom"));
        Assert.False(ReasonText.Is(null, "RowNoRoom"));
    }

    /// <summary>
    /// An error Zooid raised keeps its kept text, and any other keeps its message.
    /// True: a row shows Zooid's own errors translated, and others as they came.
    /// False: a translated error would lose its key, or another error its words.
    /// </summary>
    [Fact]
    public void Of_Exception_KeepsTheReasonOrTheMessage()
    {
        Assert.True(ReasonText.Is(ReasonText.Of(new ReasonException("RowNoSpace")), "RowNoSpace"));
        Assert.True(ReasonText.Is(ReasonText.Of(new ReasonIOException("RowNoSpace")), "RowNoSpace"));
        Assert.Equal("disk gone", ReasonText.Of(new IOException("disk gone")));
    }

    /// <summary>
    /// Several reasons kept together read as each in turn, and one reason is kept as it is.
    /// True: a row that failed in two ways says both.
    /// False: one of the failures would be lost, or a single reason wrapped for nothing.
    /// </summary>
    [Fact]
    public void Join_ReadsEachInTurn()
    {
        var one = ReasonText.Of("RowNoSpace");
        var joined = ReasonText.Join(new[] { one, "plain words." });

        Assert.Equal("Not enough free space. plain words.", ReasonText.English(joined));
        Assert.Equal(one, ReasonText.Join(new[] { one }));
    }

    /// <summary>
    /// Clean strips control characters from plain text and from each value of kept text, and keeps the key.
    /// True: a reason another server sent is safe to keep and still reads translated.
    /// False: a peer could slip control characters into a row, or a clean would break kept text.
    /// </summary>
    [Fact]
    public void Clean_KeepsTheKeyAndCleansValues()
    {
        var cleaned = ReasonText.Clean(ReasonText.Of("LinkUnreachable", "D\u0007en"));

        Assert.Equal("Den could not be reached.", ReasonText.English(cleaned));
        Assert.Equal("ab", ReasonText.Clean("a\u0001b"));
        Assert.Null(ReasonText.Clean(null));
    }

    /// <summary>
    /// A body is read as kept text the other server sent, a JSON string, or plain words, and an empty one says so.
    /// True: a peer's refusal reads translated here, whatever shape the body took.
    /// False: a JSON quoted reason would show its quotes and raw key.
    /// </summary>
    [Fact]
    public void FromBody_ReadsEveryShape()
    {
        var kept = ReasonText.Of("PoolOffline");
        var json = System.Text.Json.JsonSerializer.Serialize(kept);

        Assert.Equal("The pool cache's storage is offline.", ReasonText.English(ReasonText.FromBody(json)));
        Assert.Equal("plain refusal", ReasonText.English(ReasonText.FromBody("  plain refusal ")));
        Assert.Equal("No detail", ReasonText.English(ReasonText.FromBody(" ")));
        Assert.Equal("No detail", ReasonText.English(ReasonText.FromBody(null)));
    }

    /// <summary>
    /// Text that only looks like kept text, or names something that cannot be a key, reads as it is.
    /// True: a peer cannot make a row read a malformed key.
    /// False: odd text would throw or read as a key.
    /// </summary>
    [Theory]
    [InlineData("\uE000not json")]
    [InlineData("\uE000[]")]
    [InlineData("\uE000[\"has space\"]")]
    [InlineData("\uE000[\"9Key\"]")]
    public void Read_Malformed_ReadsAsItIs(string text)
    {
        Assert.Equal(text, ReasonText.English(text));
        Assert.False(ReasonText.Is(text, "has space"));
    }

    /// <summary>
    /// A null argument throws.
    /// True: a caller bug shows at once.
    /// False: a null key or error would be kept as empty text.
    /// </summary>
    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => ReasonText.Of((string)null!));
        Assert.Throws<ArgumentNullException>(() => ReasonText.Of((Exception)null!));
        Assert.Throws<ArgumentNullException>(() => ReasonText.Join(null!));
    }

    /// <summary>
    /// Kept text holds only characters XML can hold, nested values and lists included.
    /// True: a reason kept in the settings file reads back at the next start.
    /// False: the file does not read and Jellyfin starts the plugin from defaults.
    /// </summary>
    [Fact]
    public void Of_IsValidXml()
    {
        var kept = ReasonText.Join(new[] { ReasonText.Of("RunNoServerReachable"), ReasonText.Of("LinkNotAllowedFor", ReasonText.Of("ReasonNoDetail")) });

        Assert.Equal(kept, System.Xml.XmlConvert.VerifyXmlChars(kept));
    }

}
