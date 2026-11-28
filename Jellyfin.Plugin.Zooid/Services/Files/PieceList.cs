using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.Zooid.Services.Files;

/// <summary>
/// A file's SHA-256 of each 1 MiB piece, and the File ID made from them, the same on every server for the same bytes.
/// </summary>
public sealed class PieceList
{
    /// <summary>The size of one piece.</summary>
    public const int PieceSize = 1024 * 1024;

    private readonly byte[][] _pieces;

    /// <summary>
    /// Initializes a new instance of the <see cref="PieceList"/> class.
    /// </summary>
    /// <param name="size">The file's size in bytes.</param>
    /// <param name="pieces">The hash of each piece, in order.</param>
    public PieceList(long size, IReadOnlyList<byte[]> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        if (pieces.Count != PieceCount(size))
        {
            throw new ArgumentException("The number of pieces does not fit the size.", nameof(pieces));
        }

        Size = size;
        _pieces = new byte[pieces.Count][];
        for (var i = 0; i < pieces.Count; i++)
        {
            _pieces[i] = (byte[])pieces[i].Clone();
        }

        FileId = MakeFileId(size, _pieces);
    }

    /// <summary>Gets the file's size in bytes.</summary>
    public long Size { get; }

    /// <summary>Gets the File ID: the size and a hash of every piece hash.</summary>
    public string FileId { get; }

    /// <summary>Gets how many pieces the file has.</summary>
    public int Count => _pieces.Length;

    /// <summary>
    /// Gets how many pieces a file of a size has.
    /// </summary>
    /// <param name="size">The size in bytes.</param>
    /// <returns>The number of pieces. An empty file has none.</returns>
    public static int PieceCount(long size) => checked((int)((size + PieceSize - 1) / PieceSize));

    /// <summary>
    /// Hashes a whole stream into a piece list.
    /// </summary>
    /// <param name="stream">The file's bytes, read from the start.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The piece list.</returns>
    public static async Task<PieceList> HashAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var pieces = new List<byte[]>();
        var buffer = new byte[PieceSize];
        long size = 0;
        while (true)
        {
            var filled = 0;
            while (filled < PieceSize)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(filled, PieceSize - filled), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                filled += read;
            }

            if (filled == 0)
            {
                break;
            }

            pieces.Add(SHA256.HashData(buffer.AsSpan(0, filled)));
            size += filled;
            if (filled < PieceSize)
            {
                break;
            }
        }

        return new PieceList(size, pieces);
    }

    /// <summary>
    /// Checks one piece's bytes against its hash.
    /// </summary>
    /// <param name="index">The piece's index.</param>
    /// <param name="bytes">The bytes received for it.</param>
    /// <returns><c>true</c> when the bytes are the piece, at its full length.</returns>
    public bool Matches(int index, ReadOnlySpan<byte> bytes)
    {
        if (index < 0 || index >= _pieces.Length || bytes.Length != LengthOf(index))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), _pieces[index]);
    }

    /// <summary>
    /// Gets the length of one piece. Every piece is full but the last.
    /// </summary>
    /// <param name="index">The piece's index.</param>
    /// <returns>Its length in bytes.</returns>
    public int LengthOf(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _pieces.Length);
        return index < _pieces.Length - 1 ? PieceSize : (int)(Size - ((long)index * PieceSize));
    }

    /// <summary>
    /// Writes the piece hashes as one block, for storage or sending.
    /// </summary>
    /// <returns>The hashes, 32 bytes each, in order.</returns>
    public byte[] ToBytes()
    {
        var output = new byte[_pieces.Length * 32];
        for (var i = 0; i < _pieces.Length; i++)
        {
            _pieces[i].CopyTo(output, i * 32);
        }

        return output;
    }

    /// <summary>
    /// Reads a block from <see cref="ToBytes"/>, and checks it against the File ID it should have.
    /// </summary>
    /// <param name="size">The file's size.</param>
    /// <param name="bytes">The hashes.</param>
    /// <param name="expectedFileId">The File ID the list must make, or null to skip the check.</param>
    /// <returns>The piece list, or null when the block is malformed or makes another File ID.</returns>
    public static PieceList? FromBytes(long size, ReadOnlySpan<byte> bytes, string? expectedFileId)
    {
        if (size < 0 || bytes.Length % 32 != 0 || bytes.Length / 32 != PieceCount(size))
        {
            return null;
        }

        var pieces = new List<byte[]>(bytes.Length / 32);
        for (var i = 0; i < bytes.Length; i += 32)
        {
            pieces.Add(bytes.Slice(i, 32).ToArray());
        }

        var list = new PieceList(size, pieces);
        return expectedFileId is null || string.Equals(list.FileId, expectedFileId, StringComparison.Ordinal) ? list : null;
    }

    /// <summary>
    /// Gets the size a File ID names.
    /// </summary>
    /// <param name="fileId">The File ID.</param>
    /// <returns>The size, or null when the ID is malformed.</returns>
    public static long? SizeOf(string? fileId)
    {
        var dash = fileId?.IndexOf('-', StringComparison.Ordinal) ?? -1;
        return dash > 0 && long.TryParse(fileId![..dash], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var size) ? size : null;
    }

    private static string MakeFileId(long size, byte[][] pieces)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var piece in pieces)
        {
            hash.AppendData(piece);
        }

        return size.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
