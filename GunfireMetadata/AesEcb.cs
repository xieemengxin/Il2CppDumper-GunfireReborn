using System;
using System.Security.Cryptography;

namespace BepInEx.Unity.IL2CPP.Metadata;

/// <summary>
///     AES ECB decryption without padding. The game decrypts each 16-byte block of its packed metadata
///     independently - no IV, no chaining - so <see cref="PaddingMode.None" /> is deliberate here and the
///     caller decides what to do with any trailing padding block.
/// </summary>
internal static class AesEcb
{
    public const int BlockSize = 16;

    public static byte[] Decrypt(byte[] key, byte[] source, int sourceOffset, int byteCount)
    {
        var destination = new byte[byteCount];
        DecryptInto(key, source, sourceOffset, byteCount, destination, 0);
        return destination;
    }

    public static void DecryptInto(byte[] key,
                                   byte[] source,
                                   int sourceOffset,
                                   int byteCount,
                                   byte[] destination,
                                   int destinationOffset)
    {
        if (key == null) throw new ArgumentNullException(nameof(key));
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (destination == null) throw new ArgumentNullException(nameof(destination));

        if (byteCount <= 0 || byteCount % BlockSize != 0)
            throw new ArgumentException($"Byte count must be a positive multiple of {BlockSize}, got {byteCount}",
                                        nameof(byteCount));
        if (sourceOffset < 0 || sourceOffset + byteCount > source.Length)
            throw new ArgumentOutOfRangeException(nameof(sourceOffset), "Source range is out of bounds");
        if (destinationOffset < 0 || destinationOffset + byteCount > destination.Length)
            throw new ArgumentOutOfRangeException(nameof(destinationOffset), "Destination range is out of bounds");

        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.Key = key;

        using var transform = aes.CreateDecryptor();
        var written = transform.TransformBlock(source, sourceOffset, byteCount, destination, destinationOffset);
        if (written != byteCount)
            throw new CryptographicException($"AES produced {written} bytes, expected {byteCount}");
    }

    /// <summary>
    ///     Checks whether the plaintext ends in valid PKCS#7 padding. Together with the expected sanity value
    ///     this forms the oracle used to recognise the master key: a wrong key is vanishingly unlikely to
    ///     satisfy both at once.
    /// </summary>
    public static bool HasValidPkcs7Tail(byte[] plaintext)
    {
        if (plaintext == null || plaintext.Length == 0) return false;

        int padding = plaintext[plaintext.Length - 1];
        if (padding < 1 || padding > BlockSize || padding > plaintext.Length) return false;

        for (var i = plaintext.Length - padding; i < plaintext.Length; i++)
            if (plaintext[i] != padding)
                return false;

        return true;
    }
}
