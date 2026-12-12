using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BepInEx.Unity.IL2CPP.Metadata;

/// <summary>A single section of a PE64 image.</summary>
internal readonly struct PeSection
{
    private const uint MemExecute = 0x20000000;

    public PeSection(string name, uint rva, uint virtualSize, long rawPointer, uint rawSize, uint characteristics)
    {
        Name = name;
        Rva = rva;
        VirtualSize = virtualSize;
        RawPointer = rawPointer;
        RawSize = rawSize;
        Characteristics = characteristics;
    }

    public string Name { get; }
    public uint Rva { get; }
    public uint VirtualSize { get; }
    public long RawPointer { get; }
    public uint RawSize { get; }
    public uint Characteristics { get; }

    /// <summary>How much space the section takes once mapped; old linkers emit a zero VirtualSize.</summary>
    public uint MappedSize => VirtualSize > RawSize ? VirtualSize : RawSize;

    public bool IsExecutable => (Characteristics & MemExecute) != 0;
}

/// <summary>
///     A minimal read-only view over a PE64 image: sections, address translation and byte search only.
///     Imports, relocations and symbols are deliberately not parsed - this exists purely to pull
///     constants back out of a shipped native module.
/// </summary>
internal sealed class PeImageReader : IDisposable
{
    private const ushort DosMagic = 0x5A4D;
    private const uint PeSignature = 0x00004550;
    private const ushort Pe32PlusMagic = 0x020B;
    private const int SectionHeaderSize = 40;

    private readonly FileStream stream;
    private readonly List<PeSection> sections = new();

    private PeImageReader(FileStream stream) => this.stream = stream;

    public ulong ImageBase { get; private set; }

    public IReadOnlyList<PeSection> Sections => sections;

    public static PeImageReader Open(string path)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var reader = new PeImageReader(fs);

        try
        {
            reader.Parse();
        }
        catch
        {
            fs.Dispose();
            throw;
        }

        return reader;
    }

    private void Parse()
    {
        if (ReadUInt16(0) != DosMagic)
            throw new InvalidDataException("Not a PE file: missing MZ signature");

        long peOffset = ReadUInt32(0x3C);
        if (ReadUInt32(peOffset) != PeSignature)
            throw new InvalidDataException("Not a PE file: missing PE signature");

        var coff = peOffset + 4;
        int sectionCount = ReadUInt16(coff + 2);
        int optionalSize = ReadUInt16(coff + 16);
        var optional = coff + 20;

        if (ReadUInt16(optional) != Pe32PlusMagic)
            throw new InvalidDataException("Only PE32+ (x64) images are supported");

        ImageBase = ReadUInt64(optional + 24);

        var table = optional + optionalSize;
        for (var i = 0; i < sectionCount; i++)
        {
            var entry = table + i * SectionHeaderSize;
            var raw = ReadBytes(entry, 8);
            var nul = Array.IndexOf(raw, (byte)0);
            var name = Encoding.ASCII.GetString(raw, 0, nul < 0 ? 8 : nul);

            // Section header layout:
            // Name[8] VirtualSize@8 VirtualAddress@12 SizeOfRawData@16 PointerToRawData@20 Characteristics@36
            sections.Add(new PeSection(name,
                                       ReadUInt32(entry + 12),
                                       ReadUInt32(entry + 8),
                                       ReadUInt32(entry + 20),
                                       ReadUInt32(entry + 16),
                                       ReadUInt32(entry + 36)));
        }
    }

    public bool TryGetSection(string name, out PeSection section)
    {
        foreach (var s in sections)
        {
            if (!string.Equals(s.Name, name, StringComparison.Ordinal)) continue;
            section = s;
            return true;
        }

        section = default;
        return false;
    }

    public byte[] ReadSection(in PeSection section) => ReadBytes(section.RawPointer, checked((int)section.RawSize));

    public bool TryRvaToFileOffset(uint rva, out long offset)
    {
        foreach (var s in sections)
        {
            if (rva < s.Rva || rva >= s.Rva + s.MappedSize) continue;

            var delta = rva - s.Rva;
            // Falls in the tail that only exists in memory, with no backing bytes in the file
            if (delta >= s.RawSize) break;

            offset = s.RawPointer + delta;
            return true;
        }

        offset = 0;
        return false;
    }

    public bool TryFileOffsetToRva(long offset, out uint rva)
    {
        foreach (var s in sections)
        {
            if (offset < s.RawPointer || offset >= s.RawPointer + s.RawSize) continue;
            rva = (uint)(s.Rva + (offset - s.RawPointer));
            return true;
        }

        rva = 0;
        return false;
    }

    /// <summary>
    ///     Searches the whole file for a byte sequence and returns the first matching file offset, or -1.
    ///     Scans in overlapping chunks so a multi-hundred-megabyte module never lands in memory at once.
    /// </summary>
    public long FindBytes(byte[] needle)
    {
        if (needle == null || needle.Length == 0)
            throw new ArgumentException("needle must not be empty", nameof(needle));

        const int chunkSize = 8 * 1024 * 1024;
        var overlap = needle.Length - 1;
        var buffer = new byte[chunkSize + overlap];

        long basePosition = 0;
        var carried = 0;
        stream.Position = 0;

        while (true)
        {
            var read = stream.Read(buffer, carried, chunkSize);
            if (read <= 0) return -1;

            var available = carried + read;
            var limit = available - needle.Length;

            for (var i = 0; i <= limit; i++)
            {
                var j = 0;
                while (j < needle.Length && buffer[i + j] == needle[j]) j++;
                if (j == needle.Length) return basePosition + i;
            }

            if (available <= overlap) return -1;

            Buffer.BlockCopy(buffer, available - overlap, buffer, 0, overlap);
            basePosition += available - overlap;
            carried = overlap;
        }
    }

    private byte[] ReadBytes(long offset, int count)
    {
        var buffer = new byte[count];
        stream.Position = offset;

        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer, read, count - read);
            if (n <= 0) throw new EndOfStreamException($"Reading {count} bytes at 0x{offset:X} ran past end of file");
            read += n;
        }

        return buffer;
    }

    private ushort ReadUInt16(long offset) => BitConverter.ToUInt16(ReadBytes(offset, 2), 0);
    private uint ReadUInt32(long offset) => BitConverter.ToUInt32(ReadBytes(offset, 4), 0);
    private ulong ReadUInt64(long offset) => BitConverter.ToUInt64(ReadBytes(offset, 8), 0);

    public void Dispose() => stream.Dispose();
}
