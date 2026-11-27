using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Gecit.Core.Workflow;

/// <summary>
/// Streaming AES-256-GCM file format ("GENC1"):
///   magic "GENC1" | u8 keyIdLen | keyId | 8-byte nonce prefix | chunks
///   chunk: u32 plaintextLen | ciphertext | 16-byte tag ; nonce = prefix || u32 chunkIndex ; AAD = u32 index || u8 isFinal
/// The final chunk is authenticated as final, so truncation and reordering are detected.
/// </summary>
public static class FileCrypto
{
    private const int ChunkSize = 64 * 1024;
    private static readonly byte[] Magic = "GENC1"u8.ToArray();

    public static async Task EncryptAsync(Stream input, Stream output, string keyId, byte[] key, CancellationToken ct)
    {
        using var gcm = new AesGcm(key, 16);
        var prefix = RandomNumberGenerator.GetBytes(8);
        var kid = Encoding.UTF8.GetBytes(keyId);
        await output.WriteAsync(Magic, ct);
        output.WriteByte((byte)kid.Length);
        await output.WriteAsync(kid, ct);
        await output.WriteAsync(prefix, ct);

        var buf = new byte[ChunkSize];
        var next = new byte[ChunkSize];
        int len = await ReadFullAsync(input, buf, ct);
        uint index = 0;
        while (true)
        {
            int nextLen = len == ChunkSize ? await ReadFullAsync(input, next, ct) : 0;
            bool final = nextLen == 0;
            var nonce = Nonce(prefix, index);
            var aad = Aad(index, final);
            var cipher = new byte[len];
            var tag = new byte[16];
            gcm.Encrypt(nonce, buf.AsSpan(0, len), cipher, tag, aad);
            var hdr = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(hdr, (uint)len);
            await output.WriteAsync(hdr, ct);
            await output.WriteAsync(cipher, ct);
            await output.WriteAsync(tag, ct);
            if (final) break;
            (buf, next) = (next, buf);
            len = nextLen;
            index++;
        }
    }

    public static async Task<string> ReadKeyIdAsync(Stream input, CancellationToken ct)
    {
        var magic = new byte[5];
        await input.ReadExactlyAsync(magic, ct);
        if (!magic.SequenceEqual(Magic)) throw new CryptographicException("Not a GENC1 file");
        var kl = input.ReadByte();
        var kid = new byte[kl];
        await input.ReadExactlyAsync(kid, ct);
        return Encoding.UTF8.GetString(kid);
    }

    /// <summary>Input must be positioned right after the key id (see <see cref="ReadKeyIdAsync"/>).</summary>
    public static async Task DecryptAsync(Stream input, Stream output, byte[] key, CancellationToken ct)
    {
        using var gcm = new AesGcm(key, 16);
        var prefix = new byte[8];
        await input.ReadExactlyAsync(prefix, ct);
        uint index = 0;
        var hdr = new byte[4];
        while (true)
        {
            if (await ReadFullAsync(input, hdr, ct) != 4) throw new CryptographicException("Truncated ciphertext (no final chunk)");
            var len = (int)BinaryPrimitives.ReadUInt32BigEndian(hdr);
            if (len > ChunkSize) throw new CryptographicException("Invalid chunk length");
            var cipher = new byte[len];
            var tag = new byte[16];
            await input.ReadExactlyAsync(cipher, ct);
            await input.ReadExactlyAsync(tag, ct);
            var plain = new byte[len];
            // Peek: is this the final chunk? Try final first when no more data follows.
            bool final = input.Position >= input.Length;
            gcm.Decrypt(Nonce(prefix, index), cipher, tag, plain, Aad(index, final)); // throws AuthenticationTagMismatchException
            await output.WriteAsync(plain, ct);
            if (final) break;
            index++;
        }
    }

    private static byte[] Nonce(byte[] prefix, uint index)
    {
        var n = new byte[12];
        prefix.CopyTo(n, 0);
        BinaryPrimitives.WriteUInt32BigEndian(n.AsSpan(8), index);
        return n;
    }

    private static byte[] Aad(uint index, bool final)
    {
        var a = new byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(a, index);
        a[4] = final ? (byte)1 : (byte)0;
        return a;
    }

    private static async Task<int> ReadFullAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(total), ct);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
