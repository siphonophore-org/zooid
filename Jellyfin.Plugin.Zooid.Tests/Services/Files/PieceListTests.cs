using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Files;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Files;

/// <summary>
/// A piece list must give the same File ID for the same bytes and catch any changed piece.
/// </summary>
public class PieceListTests
{
    private static byte[] Bytes(int length, byte seed = 1)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>
    /// The same bytes give the same File ID, and other bytes another.
    /// True: every server agrees what a file is.
    /// False: copies of one file would look different, or different files alike.
    /// </summary>
    [Fact]
    public async Task HashAsync_SameBytesSameId_OtherBytesOtherId()
    {
        var data = Bytes((PieceList.PieceSize * 2) + 10);

        var first = await PieceList.HashAsync(new MemoryStream(data), CancellationToken.None);
        var second = await PieceList.HashAsync(new MemoryStream(data), CancellationToken.None);
        data[PieceList.PieceSize + 5] ^= 1;
        var changed = await PieceList.HashAsync(new MemoryStream(data), CancellationToken.None);

        Assert.Equal(first.FileId, second.FileId);
        Assert.NotEqual(first.FileId, changed.FileId);
        Assert.Equal(3, first.Count);
    }

    /// <summary>
    /// Each piece checks against its own bytes, and a changed byte fails.
    /// True: a bad piece from a holder is caught before Jellyfin sees it.
    /// False: corrupted bytes would play.
    /// </summary>
    [Fact]
    public async Task Matches_GoodAndBadPiece()
    {
        var data = Bytes(PieceList.PieceSize + 100);
        var list = await PieceList.HashAsync(new MemoryStream(data), CancellationToken.None);
        var last = data.AsSpan(PieceList.PieceSize).ToArray();

        Assert.True(list.Matches(0, data.AsSpan(0, PieceList.PieceSize)));
        Assert.True(list.Matches(1, last));
        last[0] ^= 1;
        Assert.False(list.Matches(1, last));
    }

    /// <summary>
    /// A piece with the wrong length or index fails.
    /// True: a short read is never taken as a whole piece.
    /// False: a truncated piece could pass.
    /// </summary>
    [Fact]
    public async Task Matches_WrongLengthOrIndex_False()
    {
        var data = Bytes(100);
        var list = await PieceList.HashAsync(new MemoryStream(data), CancellationToken.None);

        Assert.False(list.Matches(0, data.AsSpan(0, 99)));
        Assert.False(list.Matches(1, data));
        Assert.False(list.Matches(-1, data));
    }

    /// <summary>
    /// A list round trips through bytes and refuses one that makes another File ID.
    /// True: a list fetched from a holder is checked against the ID it claims.
    /// False: a holder could send a list for other bytes.
    /// </summary>
    [Fact]
    public async Task FromBytes_RoundTripsAndChecksId()
    {
        var data = Bytes((PieceList.PieceSize * 3) + 1);
        var list = await PieceList.HashAsync(new MemoryStream(data), CancellationToken.None);
        var block = list.ToBytes();

        Assert.Equal(list.FileId, PieceList.FromBytes(list.Size, block, list.FileId)?.FileId);
        block[0] ^= 1;
        Assert.Null(PieceList.FromBytes(list.Size, block, list.FileId));
        Assert.Null(PieceList.FromBytes(list.Size + PieceList.PieceSize, list.ToBytes(), null));
    }

    /// <summary>
    /// An empty file has no pieces and a stable ID.
    /// True: empty companion files still sync.
    /// False: an empty file would throw.
    /// </summary>
    [Fact]
    public async Task HashAsync_Empty_NoPieces()
    {
        var list = await PieceList.HashAsync(new MemoryStream(), CancellationToken.None);

        Assert.Equal(0, list.Count);
        Assert.Equal(0, PieceList.SizeOf(list.FileId));
    }

    /// <summary>
    /// A File ID names its size, and a malformed one names none.
    /// True: a size check can run before any download.
    /// False: a malformed ID would throw.
    /// </summary>
    [Theory]
    [InlineData("1234-abcd", 1234L)]
    [InlineData("abcd", null)]
    [InlineData(null, null)]
    [InlineData("-5-abc", null)]
    public void SizeOf_Parses(string? id, long? expected)
    {
        Assert.Equal(expected, PieceList.SizeOf(id));
    }
}
