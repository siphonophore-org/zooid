using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Files;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Files;

/// <summary>
/// A piece checked stream must give out only bytes of pieces that match the piece list, cut to the range asked for.
/// </summary>
public sealed class PieceCheckedStreamTests
{
    private static readonly byte[] Data = Make((PieceList.PieceSize * 2) + (PieceList.PieceSize / 2));

    private static byte[] Make(int length)
    {
        var bytes = new byte[length];
        new Random(7).NextBytes(bytes);
        return bytes;
    }

    private static Task<PieceList> ListAsync() => PieceList.HashAsync(new MemoryStream(Data), CancellationToken.None);

    /// <summary>
    /// The whole file comes through unchanged when every piece matches.
    /// True: a holder's good copy plays as the source's file.
    /// False: a good holder would corrupt or cut the stream.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WholeFile_ComesThrough()
    {
        using var stream = new PieceCheckedStream(new MemoryStream(Data), await ListAsync(), 0, 0, Data.Length - 1);
        using var output = new MemoryStream();

        await stream.CopyToAsync(output);

        Assert.Equal(Data, output.ToArray());
    }

    /// <summary>
    /// A range that starts and ends inside pieces gives out only its own bytes, from whole pieces checked first.
    /// True: a seek plays the right bytes from a holder.
    /// False: a player would get the bytes before its seek point, or past its range.
    /// </summary>
    [Fact]
    public async Task ReadAsync_RangeInsidePieces_GivesOnlyThatRange()
    {
        var start = PieceList.PieceSize + 10;
        var end = (PieceList.PieceSize * 2) + 5;
        using var stream = new PieceCheckedStream(new MemoryStream(Data, PieceList.PieceSize, Data.Length - PieceList.PieceSize), await ListAsync(), PieceList.PieceSize, start, end);
        var output = new byte[end - start + 1];

        var read = stream.ReadAtLeast(output, output.Length, throwOnEndOfStream: false);

        Assert.Equal(output.Length, read);
        Assert.Equal(Data.AsSpan(start, output.Length).ToArray(), output);
        Assert.Equal(0, stream.Read(new byte[1], 0, 1));
    }

    /// <summary>
    /// A piece that does not match stops the read with a mismatch, after the good pieces before it were given out.
    /// True: a holder sending wrong bytes is caught before a player sees them.
    /// False: a bad holder could play corrupt or planted bytes.
    /// </summary>
    [Fact]
    public async Task ReadAsync_BadPiece_Throws()
    {
        var bad = (byte[])Data.Clone();
        bad[PieceList.PieceSize + 3] ^= 0xFF;
        using var stream = new PieceCheckedStream(new MemoryStream(bad), await ListAsync(), 0, 0, Data.Length - 1);
        var first = new byte[PieceList.PieceSize];

        Assert.Equal(PieceList.PieceSize, await stream.ReadAtLeastAsync(first, first.Length));
        var thrown = await Assert.ThrowsAsync<PieceMismatchException>(() => stream.ReadAsync(new byte[16]).AsTask());

        Assert.Equal(1, thrown.Index);
        Assert.Equal(Data.AsSpan(0, PieceList.PieceSize).ToArray(), first);
    }

    /// <summary>
    /// A server that stops partway through a piece fails the read as dropped, not as a bad piece.
    /// True: a dropped holder is resumed or replaced like any dropped stream.
    /// False: a short read would be served, or taken for corruption.
    /// </summary>
    [Fact]
    public async Task ReadAsync_ShortPiece_ThrowsDropped()
    {
        using var stream = new PieceCheckedStream(new MemoryStream(Data, 0, 100), await ListAsync(), 0, 0, Data.Length - 1);

        var thrown = await Assert.ThrowsAnyAsync<IOException>(() => stream.ReadAsync(new byte[16]).AsTask());

        Assert.IsNotType<PieceMismatchException>(thrown);
    }

    /// <summary>
    /// A start that is not at a piece boundary, or a range past the file, is refused.
    /// True: only a range that can be checked piece by piece is read.
    /// False: bytes could be given out that no hash covers.
    /// </summary>
    [Fact]
    public async Task Constructor_UncheckableRange_Throws()
    {
        var list = await ListAsync();

        Assert.Throws<ArgumentOutOfRangeException>(() => new PieceCheckedStream(Stream.Null, list, 5, 5, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PieceCheckedStream(Stream.Null, list, 0, 0, Data.Length));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PieceCheckedStream(Stream.Null, list, PieceList.PieceSize, 0, 10));
    }
}
