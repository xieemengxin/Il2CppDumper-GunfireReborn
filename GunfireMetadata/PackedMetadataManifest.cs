using System;
using System.Collections.Generic;
using System.Text;

namespace BepInEx.Unity.IL2CPP.Metadata;

/// <summary>
///     The packed metadata manifest, i.e. the decrypted plaintext of
///     il2cpp_data/Resources/Firmware.dll-resources.dat. Field indices come from the decompilation of
///     sub_18031AC30 / sub_18031B160 in GameAssembly.dll.
/// </summary>
internal sealed class PackedMetadataManifest
{
    /// <summary>
    ///     The manifest's own magic. The bytes on disk are FA B1 1B AF - the il2cpp magic 0xFAB11BAF
    ///     byte-reversed - which reads as 0xAF1BB1FA little-endian. This is the byte-reversal of
    ///     <see cref="MetadataHeaderRepair.Sanity" />; the two must not be conflated.
    /// </summary>
    public const uint Sanity = 0xAF1BB1FA;

    /// <summary>Length of an il2cpp metadata header: 68 int32 fields.</summary>
    public const int MetadataHeaderLength = 272;

    public const int ChunkEntrySize = 20;
    public const int ChunkKeyLength = 16;

    private const int MaxChunkCount = 1024;

    private const int IndexTotalSize = 5;
    private const int IndexChunkCount = 6;
    private const int IndexNameBase = 7;
    private const int IndexKeyBase = 9;
    private const int IndexChunkTable = 11;
    private const int IndexHeaderOffset = 13;
    private const int IndexHeaderLength = 14;

    private readonly List<Chunk> chunks = new();

    private PackedMetadataManifest() { }

    public int TotalSize { get; private set; }

    /// <summary>The 272-byte il2cpp header, still scrambled; MetadataHeaderRepair puts it back in order.</summary>
    public byte[] MetadataHeader { get; private set; }

    public IReadOnlyList<Chunk> Chunks => chunks;

    internal sealed class Chunk
    {
        public Chunk(string fileName, byte[] key, int plainSize)
        {
            FileName = fileName;
            Key = key;
            PlainSize = plainSize;
        }

        /// <summary>File name relative to the il2cpp_data directory, validated to hold no path separators.</summary>
        public string FileName { get; }

        public byte[] Key { get; }

        public int PlainSize { get; }
    }

    public static bool TryParse(byte[] plaintext, out PackedMetadataManifest manifest, out string error)
    {
        manifest = null;

        if (plaintext == null || plaintext.Length < 4)
        {
            error = "Manifest plaintext is empty or too short";
            return false;
        }

        if (BitConverter.ToUInt32(plaintext, 0) != Sanity)
        {
            error = $"Manifest sanity mismatch, expected 0x{Sanity:X8}";
            return false;
        }

        if (!TryReadInt(plaintext, IndexTotalSize, out var totalSize) || totalSize <= 0)
        {
            error = "Manifest has no usable TotalSize";
            return false;
        }

        if (!TryReadInt(plaintext, IndexChunkCount, out var chunkCount) ||
            chunkCount <= 0 || chunkCount > MaxChunkCount)
        {
            error = $"Illegal chunk count: {chunkCount}";
            return false;
        }

        if (!TryReadInt(plaintext, IndexNameBase, out var nameBase) ||
            !TryReadInt(plaintext, IndexKeyBase, out var keyBase) ||
            !TryReadInt(plaintext, IndexChunkTable, out var tableBase) ||
            !TryReadInt(plaintext, IndexHeaderOffset, out var headerOffset) ||
            !TryReadInt(plaintext, IndexHeaderLength, out var headerLength))
        {
            error = "Manifest header fields run past the end of the plaintext";
            return false;
        }

        if (headerLength != MetadataHeaderLength)
        {
            error = $"Header length is {headerLength}, expected {MetadataHeaderLength}";
            return false;
        }

        if (headerOffset < 0 || headerOffset + headerLength > plaintext.Length)
        {
            error = "Header blob range is out of bounds";
            return false;
        }

        var result = new PackedMetadataManifest
        {
            TotalSize = totalSize,
            MetadataHeader = new byte[headerLength]
        };
        Buffer.BlockCopy(plaintext, headerOffset, result.MetadataHeader, 0, headerLength);

        long sum = 0;
        for (var i = 0; i < chunkCount; i++)
        {
            var entry = tableBase + i * ChunkEntrySize;
            if (entry < 0 || entry + ChunkEntrySize > plaintext.Length)
            {
                error = $"Chunk table entry {i} is out of bounds";
                return false;
            }

            var plainSize = BitConverter.ToInt32(plaintext, entry);
            // Entry 0's deltas are implicitly zero - see the v7 == 0 special case in sub_18031B160
            var nameDelta = i == 0 ? 0 : BitConverter.ToInt32(plaintext, entry + 4);
            var keyDelta = i == 0 ? 0 : BitConverter.ToInt32(plaintext, entry + 12);

            if (plainSize <= 0 || plainSize % AesEcb.BlockSize != 0)
            {
                error = $"Chunk {i} has an illegal plaintext size: {plainSize}";
                return false;
            }

            if (!TryReadCString(plaintext, nameBase + nameDelta, out var fileName) || !IsSafeFileName(fileName))
            {
                error = $"Chunk {i} has an illegal file name";
                return false;
            }

            var keyOffset = keyBase + keyDelta;
            if (keyOffset < 0 || keyOffset + ChunkKeyLength > plaintext.Length)
            {
                error = $"Chunk {i}'s key range is out of bounds";
                return false;
            }

            var key = new byte[ChunkKeyLength];
            Buffer.BlockCopy(plaintext, keyOffset, key, 0, ChunkKeyLength);

            result.chunks.Add(new Chunk(fileName, key, plainSize));
            sum += plainSize;
        }

        if (sum != totalSize)
        {
            error = $"Chunk sizes total {sum}, which does not match TotalSize {totalSize}";
            return false;
        }

        manifest = result;
        error = null;
        return true;
    }

    private static bool TryReadInt(byte[] buffer, int fieldIndex, out int value)
    {
        var offset = fieldIndex * 4;
        if (offset < 0 || offset + 4 > buffer.Length)
        {
            value = 0;
            return false;
        }

        value = BitConverter.ToInt32(buffer, offset);
        return true;
    }

    private static bool TryReadCString(byte[] buffer, int offset, out string value)
    {
        value = null;
        if (offset < 0 || offset >= buffer.Length) return false;

        var end = offset;
        while (end < buffer.Length && buffer[end] != 0) end++;
        if (end == buffer.Length) return false; // unterminated

        value = Encoding.ASCII.GetString(buffer, offset, end - offset);
        return true;
    }

    /// <summary>
    ///     The file name comes out of a decrypted data file and gets joined into a path, so directory
    ///     traversal has to be rejected here.
    /// </summary>
    private static bool IsSafeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name == "." || name == "..") return false;

        foreach (var c in name)
        {
            if (c is '/' or '\\' or ':') return false;
            if (c < 0x20 || c > 0x7E) return false;
        }

        return true;
    }
}
