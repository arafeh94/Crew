using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Crew.Core.Widgets;

/// <summary>The password given for a packed widget doesn't open it (or none was given and it needs one).</summary>
public sealed class WrongPasswordException(string message) : Exception(message);

/// <summary>
/// A packed widget's file (.crewwidget): its .zip, encrypted with AES-256-GCM. With a password, the key comes from it
/// (PBKDF2-SHA256, a random salt): nobody opens the pack without it, and it can't be got back. Without one, the key is
/// Crew's own: any Crew opens it, while a zip tool sees only bytes (Crew's source is public, so that hides the files,
/// it doesn't protect them).
/// Layout: "CREWPACK", version (1), kind (0 Crew's key, 1 password), iterations (int32 LE), salt (16), nonce (12),
/// tag (16), then the encrypted .zip. Everything before the tag is authenticated with it, so a changed header fails.
/// </summary>
public static class PackCrypto
{
    public const string Extension = ".crewwidget";
    private static readonly byte[] Magic = "CREWPACK"u8.ToArray();
    private const byte Version = 1, CrewKey = 0, Password = 1;
    private const int Iterations = 600_000, SaltSize = 16, NonceSize = 12, TagSize = 16;
    private const int HeaderSize = 8 + 1 + 1 + 4 + SaltSize + NonceSize; // what the tag also covers
    private static readonly byte[] OwnKey = SHA256.HashData("Crew widget pack v1: hides a pack's files from zip tools; not a secret"u8);

    /// <summary>Whether the file starts like a .crewwidget (else it may be a plain .zip, as packs were before).</summary>
    public static bool IsEncrypted(string path)
    {
        Span<byte> head = stackalloc byte[Magic.Length];
        using var f = File.OpenRead(path);
        return f.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head.SequenceEqual(Magic);
    }

    /// <summary>Whether this .crewwidget needs a password to open.</summary>
    public static bool NeedsPassword(string path)
    {
        if (!IsEncrypted(path)) return false;
        Span<byte> head = stackalloc byte[10];
        using var f = File.OpenRead(path);
        return f.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head[9] == Password;
    }

    /// <summary>Encrypts a pack's .zip; with <paramref name="password"/> (not empty) only it opens it.</summary>
    public static byte[] Encrypt(byte[] zip, string? password)
    {
        var withPassword = !string.IsNullOrEmpty(password);
        var output = new byte[HeaderSize + TagSize + zip.Length];
        var header = output.AsSpan(0, HeaderSize);
        Magic.CopyTo(header);
        header[8] = Version;
        header[9] = withPassword ? Password : CrewKey;
        BinaryPrimitives.WriteInt32LittleEndian(header[10..], withPassword ? Iterations : 0);
        var salt = header.Slice(14, SaltSize);
        var nonce = header.Slice(14 + SaltSize, NonceSize);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        var key = withPassword ? Derive(password!, salt, Iterations) : OwnKey;
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, zip, output.AsSpan(HeaderSize + TagSize), output.AsSpan(HeaderSize, TagSize), header);
        return output;
    }

    /// <summary>
    /// The pack's .zip. Throws <see cref="WrongPasswordException"/> when it needs a password and this one (or none)
    /// doesn't open it, and <see cref="InvalidDataException"/> for a file that isn't a whole .crewwidget.
    /// </summary>
    public static byte[] Decrypt(byte[] data, string? password)
    {
        if (data.Length < HeaderSize + TagSize || !data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("This file isn't a packed widget.");
        var header = data.AsSpan(0, HeaderSize);
        if (header[8] != Version) throw new InvalidDataException("This pack was made by a newer Crew: update Crew to unpack it.");
        var kind = header[9];
        var iterations = BinaryPrimitives.ReadInt32LittleEndian(header[10..]);
        if (kind is not (CrewKey or Password) || kind == Password && iterations is < 1 or > 10_000_000)
            throw new InvalidDataException("This file isn't a packed widget.");
        if (kind == Password && string.IsNullOrEmpty(password)) throw new WrongPasswordException("This pack is protected with a password.");
        var salt = header.Slice(14, SaltSize);
        var nonce = header.Slice(14 + SaltSize, NonceSize);
        var key = kind == Password ? Derive(password!, salt, iterations) : OwnKey;
        var zip = new byte[data.Length - HeaderSize - TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, data.AsSpan(HeaderSize + TagSize), data.AsSpan(HeaderSize, TagSize), zip, header);
        }
        catch (AuthenticationTagMismatchException)
        {
            if (kind == Password) throw new WrongPasswordException("That password doesn't open it.");
            throw new InvalidDataException("This pack is damaged: it can't be unpacked.");
        }
        return zip;
    }

    private static byte[] Derive(string password, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);
}
