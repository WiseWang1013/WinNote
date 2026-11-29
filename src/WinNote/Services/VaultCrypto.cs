using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinNote.Models;

namespace WinNote.Services;

/// <summary>
/// 3.2 私密数据文件夹的加密信封。
/// notes.json 在私密 profile 中不再保存明文数组，而是保存这个 JSON 对象。
/// </summary>
public sealed class VaultEnvelope
{
    public string Kind { get; set; } = "winnote-vault";
    public int Version { get; set; } = 1;
    public string Salt { get; set; } = "";
    public int Iterations { get; set; } = VaultCrypto.DefaultIterations;
    public string Nonce { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Data { get; set; } = "";
}

/// <summary>
/// 私密数据文件夹的整包加密：PBKDF2-SHA256 + AES-256-GCM。
/// 密码不落盘；密码错误只能通过 GCM tag 校验发现。
/// </summary>
public static class VaultCrypto
{
    public const int DefaultIterations = 600_000;
    public const int SaltBytes = 16;
    public const int KeyBytes = 32;
    public const int NonceBytes = 12;
    public const int TagBytes = 16;
    private static readonly byte[] Aad = Encoding.UTF8.GetBytes("winnote-vault-v1");
    private static readonly byte[] MediaAad = Encoding.UTF8.GetBytes("winnote-media-v1");

    public static VaultEnvelope Encrypt(string password, byte[] plaintext)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("私密文件夹密码不能为空。", nameof(password));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var key = DeriveKey(password, salt, DefaultIterations);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[TagBytes];
        using (var aes = new AesGcm(key, TagBytes))
        {
            aes.Encrypt(nonce, plaintext, cipher, tag, Aad);
        }

        CryptographicOperations.ZeroMemory(key);
        return new VaultEnvelope
        {
            Salt = Convert.ToBase64String(salt),
            Iterations = DefaultIterations,
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Data = Convert.ToBase64String(cipher),
        };
    }

    public static byte[] Decrypt(VaultEnvelope envelope, string password)
    {
        if (envelope is null || envelope.Kind != "winnote-vault" || envelope.Version != 1)
        {
            throw new InvalidDataException("不是有效的 WinNote 私密数据文件。");
        }
        if (envelope.Iterations is < 100_000 or > 2_000_000)
        {
            throw new InvalidDataException("私密数据迭代次数异常。");
        }

        try
        {
            var salt = Convert.FromBase64String(envelope.Salt);
            var nonce = Convert.FromBase64String(envelope.Nonce);
            var tag = Convert.FromBase64String(envelope.Tag);
            var cipher = Convert.FromBase64String(envelope.Data);
            if (salt.Length != SaltBytes || nonce.Length != NonceBytes || tag.Length != TagBytes)
            {
                throw new InvalidDataException("私密数据字段长度异常。");
            }

            var key = DeriveKey(password, salt, envelope.Iterations);
            var plain = new byte[cipher.Length];
            using (var aes = new AesGcm(key, TagBytes))
            {
                aes.Decrypt(nonce, cipher, tag, plain, Aad);
            }
            CryptographicOperations.ZeroMemory(key);
            return plain;
        }
        catch (CryptographicException)
        {
            throw new UnauthorizedAccessException("私密文件夹密码不正确。");
        }
        catch (FormatException)
        {
            throw new InvalidDataException("私密数据格式损坏。");
        }
    }

    public static bool IsEnvelope(string json)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<VaultEnvelope>(json, JsonDefaults.Options);
            return envelope is { Kind: "winnote-vault", Version: 1 };
        }
        catch
        {
            return false;
        }
    }

    public static VaultEnvelope ReadEnvelope(string path)
    {
        var json = File.ReadAllText(path, Encoding.UTF8);
        var envelope = JsonSerializer.Deserialize<VaultEnvelope>(json, JsonDefaults.Options);
        if (envelope is null || !IsEnvelope(json))
        {
            throw new InvalidDataException("不是有效的 WinNote 私密数据文件。");
        }
        return envelope;
    }

    public static void WriteEnvelope(string path, VaultEnvelope envelope)
    {
        var json = JsonSerializer.Serialize(envelope, JsonDefaults.Options);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }

    public static byte[] DeriveKey(string password, byte[] salt, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            KeyBytes);
    }

    public static byte[] EncryptMedia(byte[] key, byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[TagBytes];
        using (var aes = new AesGcm(key, TagBytes))
        {
            aes.Encrypt(nonce, plaintext, cipher, tag, MediaAad);
        }

        var packed = new byte[NonceBytes + TagBytes + cipher.Length];
        Buffer.BlockCopy(nonce, 0, packed, 0, NonceBytes);
        Buffer.BlockCopy(tag, 0, packed, NonceBytes, TagBytes);
        Buffer.BlockCopy(cipher, 0, packed, NonceBytes + TagBytes, cipher.Length);
        return packed;
    }

    public static byte[] DecryptMedia(byte[] key, byte[] packed)
    {
        if (packed.Length < NonceBytes + TagBytes)
        {
            throw new InvalidDataException("私密附件格式损坏。");
        }

        var nonce = packed.AsSpan(0, NonceBytes).ToArray();
        var tag = packed.AsSpan(NonceBytes, TagBytes).ToArray();
        var cipher = packed.AsSpan(NonceBytes + TagBytes).ToArray();
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, cipher, tag, plain, MediaAad);
            return plain;
        }
        catch (CryptographicException)
        {
            throw new UnauthorizedAccessException("私密附件密码不正确或文件被篡改。");
        }
    }

    public static VaultEnvelope EncryptWithKey(byte[] key, byte[] salt, int iterations, byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(key);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[TagBytes];
        using (var aes = new AesGcm(key, TagBytes))
        {
            aes.Encrypt(nonce, plaintext, cipher, tag, Aad);
        }

        return new VaultEnvelope
        {
            Salt = Convert.ToBase64String(salt),
            Iterations = iterations,
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Data = Convert.ToBase64String(cipher),
        };
    }

    private static byte[] DeriveKeyInternal(string password, byte[] salt, int iterations)
    {
        return DeriveKey(password, salt, iterations);
    }
}
