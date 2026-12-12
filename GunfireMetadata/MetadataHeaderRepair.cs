using System;
using System.Collections.Generic;

namespace BepInEx.Unity.IL2CPP.Metadata;

/// <summary>
///     Repairs a packed metadata header: puts the permuted Offset fields back where they belong, restores
///     the sanity value, and decrypts the two string regions that are still XOR-obfuscated.
/// </summary>
/// <remarks>
///     The header is 34 (Offset, Count) pairs in which the Counts sit in the right slots and the Offsets have
///     been permuted. Every data region has to tile [272, metadataLength) end-to-end with no gaps, and that
///     invariant is enough to reassign the offsets from scratch - no hard-coded swap table, so a game update
///     that shuffles the fields differently still resolves.
/// </remarks>
internal static class MetadataHeaderRepair
{
    /// <summary>
    ///     The il2cpp header magic. Note this is the byte-reversal of
    ///     <see cref="PackedMetadataManifest.Sanity" />, which belongs to the manifest instead.
    /// </summary>
    public const uint Sanity = 0xFAB11BAF;

    public const int HeaderLength = 272;
    public const int FieldCount = 68;
    public const byte StringXorKey = 0x41;

    /// <summary>Upper bound (exclusive) on trailing padding after the last region: one AES block.</summary>
    private const uint TailPaddingLimit = 16;

    private const int IndexSanity = 0;
    private const int IndexStringLiteralDataOffset = 4;
    private const int IndexStringLiteralDataCount = 5;
    private const int IndexStringOffset = 6;
    private const int IndexStringCount = 7;

    /// <summary>Index of the first data-region field; everything before it is sanity and version.</summary>
    private const int FirstDataField = 2;

    public static bool TryRepair(byte[] metadata, Action<string> log, out string error)
    {
        log ??= _ => { };

        if (metadata == null || metadata.Length < HeaderLength)
        {
            error = "Metadata is too short to hold a header";
            return false;
        }

        var fields = new uint[FieldCount];
        for (var i = 0; i < FieldCount; i++) fields[i] = BitConverter.ToUInt32(metadata, i * 4);

        if (!TrySolveOffsets(fields, metadata.Length, log, out var solved, out error)) return false;

        solved[IndexSanity] = Sanity;

        for (var i = 0; i < FieldCount; i++)
            Buffer.BlockCopy(BitConverter.GetBytes(solved[i]), 0, metadata, i * 4, 4);

        if (!TryXorRegion(metadata, solved[IndexStringOffset], solved[IndexStringCount], "stringData", out error))
            return false;

        if (!TryXorRegion(metadata,
                          solved[IndexStringLiteralDataOffset],
                          solved[IndexStringLiteralDataCount],
                          "stringLiteralData",
                          out error))
            return false;

        error = null;
        return true;
    }

    private static bool TrySolveOffsets(uint[] fields,
                                        int metadataLength,
                                        Action<string> log,
                                        out uint[] solved,
                                        out string error)
    {
        solved = null;

        var slots = new List<int>();
        for (var i = FirstDataField; i < FieldCount; i += 2) slots.Add(i);

        var offsets = new List<uint>(slots.Count);
        foreach (var slot in slots) offsets.Add(fields[slot]);
        offsets.Sort();

        if (offsets[0] != HeaderLength)
        {
            error = $"Lowest region offset is {offsets[0]}, expected {HeaderLength}";
            return false;
        }

        var assignment = new int[slots.Count];
        var used = new bool[slots.Count];

        if (!Assign(0, offsets, slots, fields, metadataLength, assignment, used))
        {
            error = "No offset permutation satisfies region contiguity";
            return false;
        }

        solved = (uint[])fields.Clone();
        for (var k = 0; k < assignment.Length; k++) solved[assignment[k]] = offsets[k];

        var moved = 0;
        for (var i = 0; i < FieldCount; i++)
            if (solved[i] != fields[i])
                moved++;

        log($"Header offset permutation solved, {moved} field(s) relocated");

        error = null;
        return true;
    }

    /// <summary>
    ///     Picks the owner of the k-th smallest offset. That field's Count has to bridge exactly to the next
    ///     offset, and the last one has to reach the end of the metadata. Fields that already hold the offset
    ///     are tried first so anything the game left alone stays put; duplicate Counts are resolved by
    ///     backtracking.
    /// </summary>
    private static bool Assign(int k,
                               List<uint> offsets,
                               List<int> slots,
                               uint[] fields,
                               int metadataLength,
                               int[] assignment,
                               bool[] used)
    {
        if (k == offsets.Count) return true;

        var required = k + 1 < offsets.Count
                           ? offsets[k + 1] - offsets[k]
                           : (uint)metadataLength - offsets[k];

        for (var pass = 0; pass < 2; pass++)
        for (var s = 0; s < slots.Count; s++)
        {
            if (used[s]) continue;

            var slot = slots[s];
            var isIdentity = fields[slot] == offsets[k];
            if ((pass == 0) != isIdentity) continue;
            // Interior regions must bridge exactly to the next offset. The final region may stop short of
            // the end: the packed stream is padded up to the cipher block size.
            var isLast = k + 1 == offsets.Count;
            var count = fields[slot + 1];
            if (isLast ? count > required || required - count >= TailPaddingLimit : count != required) continue;

            used[s] = true;
            assignment[k] = slot;

            if (Assign(k + 1, offsets, slots, fields, metadataLength, assignment, used)) return true;

            used[s] = false;
        }

        return false;
    }

    private static bool TryXorRegion(byte[] metadata, uint offset, uint count, string name, out string error)
    {
        error = null;
        if (count == 0) return true;

        if (offset > (uint)metadata.Length || count > (uint)metadata.Length - offset)
        {
            error = $"{name} region [{offset}, {(long)offset + count}) is out of bounds for {metadata.Length} bytes";
            return false;
        }

        var end = (int)(offset + count);
        for (var i = (int)offset; i < end; i++) metadata[i] ^= StringXorKey;

        return true;
    }
}
