using System;
using System.IO;

namespace BepInEx.Unity.IL2CPP.Metadata;

// 2026-12-11：将 BepInEx 加载器入口改成独立工具可调用的离线解密入口。
public static class PackedMetadataProvider
{
    public static byte[] Read(string gameAssemblyPath, string il2cppDataDirectory, Action<string> logInfo)
    {
        var manifestPath = Path.Combine(il2cppDataDirectory, "Resources", "Firmware.dll-resources.dat");
        var manifestCipher = File.ReadAllBytes(manifestPath);
        if (manifestCipher.Length == 0 || manifestCipher.Length % AesEcb.BlockSize != 0)
        {
            throw new InvalidDataException($"Packed manifest is {manifestCipher.Length} bytes, not a positive multiple of {AesEcb.BlockSize}");
        }

        var key = MasterKeyLocator.Locate(gameAssemblyPath, k => IsManifestKey(k, manifestCipher), logInfo);
        if (key == null)
        {
            throw new InvalidDataException("Could not recover the packed metadata master key from the game assembly");
        }

        var manifestPlain = AesEcb.Decrypt(key, manifestCipher, 0, manifestCipher.Length);

        if (!PackedMetadataManifest.TryParse(manifestPlain, out var manifest, out var parseError))
        {
            throw new InvalidDataException($"Packed manifest parse failed: {parseError}");
        }

        logInfo($"Packed manifest parsed: {manifest.Chunks.Count} chunk(s), {manifest.TotalSize} bytes total");

        var metadata = new byte[manifest.TotalSize];
        var position = 0;

        foreach (var chunk in manifest.Chunks)
        {
            var chunkPath = Path.Combine(il2cppDataDirectory, chunk.FileName);

            var chunkCipher = File.ReadAllBytes(chunkPath);
            if (chunkCipher.Length < chunk.PlainSize)
            {
                throw new InvalidDataException($"Chunk {chunk.FileName} holds {chunkCipher.Length} bytes, short of the declared {chunk.PlainSize}");
            }

            AesEcb.DecryptInto(chunk.Key, chunkCipher, 0, chunk.PlainSize, metadata, position);
            position += chunk.PlainSize;
        }

        Buffer.BlockCopy(manifest.MetadataHeader, 0, metadata, 0, manifest.MetadataHeader.Length);

        if (!MetadataHeaderRepair.TryRepair(metadata, logInfo, out var repairError))
        {
            throw new InvalidDataException($"Metadata header repair failed: {repairError}");
        }

        return metadata;
    }

    /// <summary>
    ///     The master key oracle: the right key has to produce both the expected sanity value and a valid
    ///     PKCS#7 tail.
    /// </summary>
    private static bool IsManifestKey(byte[] key, byte[] manifestCipher)
    {
        try
        {
            var plain = AesEcb.Decrypt(key, manifestCipher, 0, manifestCipher.Length);
            return BitConverter.ToUInt32(plain, 0) == PackedMetadataManifest.Sanity &&
                   AesEcb.HasValidPkcs7Tail(plain);
        }
        catch
        {
            return false;
        }
    }
}
