using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Gecit.Core.Security;

public record ParsedPublicKey(string Algorithm, byte[] Blob, string? Comment, string Fingerprint);

public static class SshKeyUtil
{
    public static readonly string[] SupportedAlgorithms =
        ["ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521", "ssh-rsa"];

    /// <summary>OpenSSH style fingerprint: SHA256:base64(sha256(blob)) without padding.</summary>
    public static string Fingerprint(byte[] blob) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');

    /// <summary>Parses an authorized_keys style line: "type base64 [comment]".</summary>
    public static ParsedPublicKey Parse(string line)
    {
        var parts = line.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new FormatException("Geçersiz açık anahtar biçimi (beklenen: 'tür base64 [yorum]').");
        var type = parts[0];
        byte[] blob;
        try { blob = Convert.FromBase64String(parts[1]); }
        catch { throw new FormatException("Açık anahtar base64 değil."); }
        string inner;
        try { inner = ReadString(blob, 0, out _); }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { throw new FormatException("Açık anahtar içeriği bozuk."); }
        if (inner != type) throw new FormatException("Anahtar türü ile içerik uyuşmuyor.");
        if (type == "ssh-ed25519") throw new NotSupportedException("UnsupportedKeyType: ed25519 bu sürümde desteklenmiyor (ECDSA veya RSA>=3072 kullanın).");
        if (type == "ssh-dss") throw new NotSupportedException("UnsupportedKeyType: DSA anahtarları güvensizdir.");
        if (!SupportedAlgorithms.Contains(type)) throw new NotSupportedException($"UnsupportedKeyType: {type}");
        if (type == "ssh-rsa")
        try
        {
            // blob: string type, mpint e, mpint n
            ReadString(blob, 0, out var off);
            var eLen = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(off)); off += 4 + eLen;
            var nLen = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(off));
            var n = blob.AsSpan(off + 4, nLen);
            var bits = (n.Length - (n[0] == 0 ? 1 : 0)) * 8;
            if (bits < 2048) throw new NotSupportedException($"UnsupportedKeyType: RSA {bits} bit < 2048.");
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { throw new FormatException("RSA anahtar içeriği bozuk."); }
        return new ParsedPublicKey(type, blob, parts.Length > 2 ? parts[2] : null, Fingerprint(blob));
    }

    private static string ReadString(byte[] b, int offset, out int next)
    {
        var len = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(offset));
        if (len < 0 || offset + 4 + len > b.Length) throw new ArgumentException("bad length");
        next = offset + 4 + len;
        return Encoding.ASCII.GetString(b, offset + 4, len);
    }
}
