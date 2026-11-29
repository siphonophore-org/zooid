using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Files;

/// <summary>
/// Reads whole pieces of a file from a server that is not trusted, checks each against the piece list, and only then
/// gives out its bytes, cut to the range a reader asked for. A piece that does not match throws <see cref="PieceMismatchException"/>.
/// </summary>
public sealed class PieceCheckedStream : Stream
{
    private readonly Stream _inner;
    private readonly PieceList _pieces;
    private readonly IDisposable? _owner;
    private readonly byte[] _piece;
    private int _index;
    private int _length;
    private int _offset;
    private long _skip;
    private long _remaining;
    private int _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PieceCheckedStream"/> class.
    /// </summary>
    /// <param name="inner">The bytes as sent, starting at a piece boundary. It is disposed with this stream.</param>
    /// <param name="pieces">The piece list from a server that vouches for the file.</param>
    /// <param name="sentFrom">The byte <paramref name="inner"/> starts at, a multiple of <see cref="PieceList.PieceSize"/>.</param>
    /// <param name="start">The first byte the reader asked for.</param>
    /// <param name="end">The last byte the reader asked for.</param>
    /// <param name="owner">Disposed with this stream, such as the response the bytes came in, or null.</param>
    public PieceCheckedStream(Stream inner, PieceList pieces, long sentFrom, long start, long end, IDisposable? owner = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(pieces);
        if (sentFrom % PieceList.PieceSize != 0 || start < sentFrom || end < start || end >= pieces.Size)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "The range must start at or after a piece boundary and end inside the file.");
        }

        _inner = inner;
        _pieces = pieces;
        _owner = owner;
        _piece = ArrayPool<byte>.Shared.Rent(PieceList.PieceSize);
        _index = (int)(sentFrom / PieceList.PieceSize);
        _skip = start - sentFrom;
        _remaining = end - start + 1;
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (_remaining <= 0 || buffer.Length == 0)
        {
            return 0;
        }

        if (_offset >= _length)
        {
            var length = NextLength();
            Check(length, _inner.ReadAtLeast(_piece.AsSpan(0, length), length, throwOnEndOfStream: false));
        }

        return Give(buffer);
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_remaining <= 0 || buffer.Length == 0)
        {
            return 0;
        }

        if (_offset >= _length)
        {
            var length = NextLength();
            Check(length, await _inner.ReadAtLeastAsync(_piece.AsMemory(0, length), length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false));
        }

        return Give(buffer.Span);
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _inner.Dispose();
            _owner?.Dispose();
            ArrayPool<byte>.Shared.Return(_piece);
        }

        base.Dispose(disposing);
    }

    /// <summary>The length of the next piece, which must be one of the file's.</summary>
    private int NextLength()
    {
        if (_index >= _pieces.Count)
        {
            throw new ReasonIOException(TranslationKeys.PiecesTooMuch);
        }

        return _pieces.LengthOf(_index);
    }

    /// <summary>Checks the piece just read, and drops the part before the reader's range.</summary>
    private void Check(int length, int read)
    {
        if (read < length)
        {
            throw new ReasonIOException(TranslationKeys.PiecesStopped, null, _index);
        }

        if (!_pieces.Matches(_index, _piece.AsSpan(0, length)))
        {
            throw new PieceMismatchException(_index);
        }

        _index++;
        _length = length;
        _offset = (int)Math.Min(_skip, length);
        _skip -= _offset;
    }

    /// <summary>Hands out checked bytes, no more than the reader asked for.</summary>
    private int Give(Span<byte> buffer)
    {
        var count = (int)Math.Min(Math.Min(buffer.Length, _length - _offset), _remaining);
        _piece.AsSpan(_offset, count).CopyTo(buffer);
        _offset += count;
        _remaining -= count;
        return count;
    }
}
