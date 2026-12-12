using System;
using System.Collections.Generic;

namespace BepInEx.Unity.IL2CPP.Metadata;

/// <summary>
///     Recovers the 16-byte master key for the packed metadata statically from GameAssembly.dll.
///     The key is written into a 16-byte stack buffer by four consecutive
///     <c>mov dword ptr [reg+disp8], imm32</c> instructions, so the scan looks for that shape and hands
///     every candidate to the oracle the caller supplies.
/// </summary>
/// <remarks>
///     An earlier design narrowed the search by locating the "Firmware.dll-resources.dat" string and
///     resolving the call next to it. That turned out to be both wrong and unnecessary: the call before the
///     string reference is the metadata-store getter, not the decryptor, and measurement showed the raw scan
///     is already selective (2 candidates across 5.4 MB of .text) and roughly twenty times faster than
///     streaming the whole 118 MB module looking for the anchor. The oracle is what actually establishes
///     correctness, so the simpler scan is strictly better.
/// </remarks>
internal static class MasterKeyLocator
{
    public const int KeyLength = 16;

    public static byte[] Locate(string gameAssemblyPath, Func<byte[], bool> oracle, Action<string> log = null)
    {
        if (oracle == null) throw new ArgumentNullException(nameof(oracle));
        log ??= _ => { };

        using var pe = PeImageReader.Open(gameAssemblyPath);

        foreach (var section in EnumerateCodeSections(pe))
        {
            var code = pe.ReadSection(section);
            var key = LocateIn(code, section.Name, oracle, log);
            if (key != null) return key;
        }

        log("No master key candidate passed the oracle");
        return null;
    }

    /// <summary>
    ///     Executable sections, with .text first: that is where the il2cpp runtime (and therefore the
    ///     metadata loader) lives. The remaining ones are only reached if a future build moves the code.
    /// </summary>
    private static IEnumerable<PeSection> EnumerateCodeSections(PeImageReader pe)
    {
        var hasText = pe.TryGetSection(".text", out var text);
        if (hasText && text.RawSize > 0) yield return text;

        foreach (var section in pe.Sections)
        {
            if (hasText && string.Equals(section.Name, ".text", StringComparison.Ordinal)) continue;
            if (section.RawSize == 0 || !section.IsExecutable) continue;
            yield return section;
        }
    }

    private static byte[] LocateIn(byte[] code, string sectionName, Func<byte[], bool> oracle, Action<string> log)
    {
        var candidates = 0;

        for (var i = 0; i < code.Length; i++)
        {
            if (code[i] != 0xC7) continue;

            var key = new byte[KeyLength];
            var pos = i;
            var complete = true;

            for (var part = 0; part < 4; part++)
            {
                if (!TryReadMovDwordImm32(code, pos, code.Length, out var imm, out var length))
                {
                    complete = false;
                    break;
                }

                key[part * 4 + 0] = (byte)imm;
                key[part * 4 + 1] = (byte)(imm >> 8);
                key[part * 4 + 2] = (byte)(imm >> 16);
                key[part * 4 + 3] = (byte)(imm >> 24);
                pos += length;
            }

            if (!complete) continue;

            candidates++;
            if (!oracle(key)) continue;

            log($"Master key found in {sectionName} after testing {candidates} candidate(s)");
            return key;
        }

        log($"Tested {candidates} candidate(s) in {sectionName} without a match");
        return null;
    }

    /// <summary>
    ///     Recognises two encodings:
    ///     <c>C7 45 disp8 imm32</c> (<c>[rbp+disp8]</c>, 7 bytes) and
    ///     <c>C7 44 24 disp8 imm32</c> (<c>[rsp+disp8]</c>, 8 bytes because of the SIB byte).
    ///     They differ in length, so the cursor has to advance by whichever form actually matched.
    /// </summary>
    private static bool TryReadMovDwordImm32(byte[] code, int pos, int end, out uint imm, out int length)
    {
        imm = 0;
        length = 0;

        if (pos < 0 || pos >= end || code[pos] != 0xC7) return false;
        if (pos + 1 >= end) return false;

        var modrm = code[pos + 1];

        if (modrm == 0x45)
        {
            if (pos + 7 > end) return false;
            imm = BitConverter.ToUInt32(code, pos + 3);
            length = 7;
            return true;
        }

        if (modrm == 0x44 && pos + 2 < end && code[pos + 2] == 0x24)
        {
            if (pos + 8 > end) return false;
            imm = BitConverter.ToUInt32(code, pos + 4);
            length = 8;
            return true;
        }

        return false;
    }
}
