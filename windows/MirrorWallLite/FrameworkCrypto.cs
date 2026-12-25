using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MirrorWall.Core;

// Only the operations missing from Framework 4.8. The wire format and handshake
// stay in CastSecurity and CastServer, shared with the full app.
internal static class FrameworkCrypto
{
    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int NCryptDeriveKey(SafeNCryptSecretHandle secret, string kdf, IntPtr parameters,
        [Out] byte[] result, int size, out int written, int flags);

    internal static byte[] RawSecret(ECDiffieHellmanCng own, ECDiffieHellmanCng peer)
    {
        using var agreement = own.DeriveSecretAgreementHandle(peer.Key);
        var bytes = new byte[32];
        // BCRYPT_KDF_RAW_SECRET returns the P-256 x-coordinate little endian.
        int status = NCryptDeriveKey(agreement, "TRUNCATE", IntPtr.Zero, bytes, bytes.Length, out int written, 0);
        if (status != 0 || written != bytes.Length)
            throw new CryptographicException($"NCryptDeriveKey failed (0x{status:X8}, {written} bytes).");
        Array.Reverse(bytes);
        return bytes;
    }

    // RFC 5869, exactly two SHA-256 blocks for Cast's two directions.
    internal static CastSecurity.SessionKeys Hkdf(byte[] secret, byte[] salt, byte[] info)
    {
        using var extract = new HMACSHA256(salt);
        byte[] prk = extract.ComputeHash(secret);
        using var expand = new HMACSHA256(prk);
        Array.Clear(prk, 0, prk.Length);
        byte[] first = expand.ComputeHash(info.Append((byte)1).ToArray());
        byte[] second = expand.ComputeHash(first.Concat(info).Append((byte)2).ToArray());
        return new CastSecurity.SessionKeys(first, second);
    }

    // P-256 signatures fit in DER short-form lengths. The two fixed-width
    // unsigned P1363 integers become minimal, nonnegative signed integers.
    internal static byte[] ToDer(byte[] raw)
    {
        if (raw.Length != 64) throw new CryptographicException();
        var der = new List<byte>(72) { 0x30, 0 };
        for (int end = 32; end <= 64; end += 32)
        {
            int start = end - 32;
            while (start < end - 1 && raw[start] == 0) start++;
            bool pad = raw[start] >= 128;
            der.Add(2);
            der.Add((byte)(end - start + (pad ? 1 : 0)));
            if (pad) der.Add(0);
            while (start < end) der.Add(raw[start++]);
        }
        der[1] = (byte)(der.Count - 2);
        return der.ToArray();
    }

    internal static byte[] FromDer(byte[] der)
    {
        if (der.Length is < 8 or > 72 || der[0] != 0x30 || der[1] != der.Length - 2)
            throw new CryptographicException();
        var raw = new byte[64];
        int pos = 2;
        for (int end = 32; end <= 64; end += 32)
        {
            if (pos + 2 > der.Length || der[pos++] != 2) throw new CryptographicException();
            int length = der[pos++];
            if (length is < 1 or > 33 || pos + length > der.Length || der[pos] >= 128)
                throw new CryptographicException();
            if (der[pos] == 0)
            {
                if (length == 1 || der[pos + 1] < 128) throw new CryptographicException();
                pos++;
                length--;
            }
            if (length > 32) throw new CryptographicException();
            Array.Copy(der, pos, raw, end - length, length);
            pos += length;
        }
        if (pos != der.Length) throw new CryptographicException();
        return raw;
    }

    internal static bool FixedTimeEquals(byte[] left, byte[] right)
    {
        if (left.Length != right.Length) return false;
        int difference = 0;
        for (int i = 0; i < left.Length; i++) difference |= left[i] ^ right[i];
        return difference == 0;
    }
}

internal sealed unsafe class CngGcm : IDisposable
{
    private readonly ProviderHandle provider;
    private readonly KeyHandle key;

    public CngGcm(byte[] secret, int tagSize)
    {
        if (secret.Length != 32 || tagSize != 16) throw new CryptographicException();
        Check(BCryptOpenAlgorithmProvider(out provider, "AES", IntPtr.Zero, 0), "open AES");
        try
        {
            const string mode = "ChainingModeGCM";
            Check(BCryptSetProperty(provider, "ChainingMode", mode, (mode.Length + 1) * 2, 0), "set GCM");
            Check(BCryptGenerateSymmetricKey(provider, out key, IntPtr.Zero, 0, secret, secret.Length, 0), "create key");
        }
        catch
        {
            provider.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        key.Dispose();
        provider.Dispose();
    }

    public void Encrypt(byte[] nonce, ReadOnlySpan<byte> plain, Span<byte> cipher, Span<byte> tag)
    {
        fixed (byte* pTag = tag) Crypt(true, nonce, plain, cipher, pTag, tag.Length);
    }

    public void Decrypt(byte[] nonce, ReadOnlySpan<byte> cipher, ReadOnlySpan<byte> tag, Span<byte> plain)
    {
        fixed (byte* pTag = tag) Crypt(false, nonce, cipher, plain, pTag, tag.Length);
    }

    private void Crypt(bool encrypt, byte[] nonce, ReadOnlySpan<byte> source, Span<byte> destination, byte* tag, int tagLength)
    {
        if (nonce.Length != 12 || source.Length != destination.Length || tagLength != 16)
            throw new CryptographicException();
        fixed (byte* iv = nonce, input = source, output = destination)
        {
            var info = new AuthInfo
            {
                Size = sizeof(AuthInfo), Version = 1, Nonce = iv, NonceLength = nonce.Length,
                Tag = tag, TagLength = tagLength,
            };
            int written;
            int status = encrypt
                ? BCryptEncrypt(key, input, source.Length, &info, null, 0, output, destination.Length, out written, 0)
                : BCryptDecrypt(key, input, source.Length, &info, null, 0, output, destination.Length, out written, 0);
            if (status != 0 || written != destination.Length)
            {
                destination.Clear();
                Check(status, encrypt ? "encrypt" : "decrypt");
                throw new CryptographicException("Unexpected GCM output length.");
            }
        }
    }

    private static void Check(int status, string operation)
    {
        if (status != 0) throw new CryptographicException($"BCrypt {operation} failed (0x{status:X8}).");
    }

    // BCRYPT_AUTHENTICATED_CIPHER_MODE_INFO, one call per message, no AAD.
    [StructLayout(LayoutKind.Sequential)]
    private struct AuthInfo
    {
        public int Size, Version;
        public byte* Nonce;
        public int NonceLength;
        public byte* AuthData;
        public int AuthDataLength;
        public byte* Tag;
        public int TagLength;
        public byte* MacContext;
        public int MacContextLength, AadLength;
        public ulong DataLength;
        public int Flags;
    }

    private sealed class ProviderHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ProviderHandle() : base(true) { }
        protected override bool ReleaseHandle() => BCryptCloseAlgorithmProvider(handle, 0) == 0;
    }

    private sealed class KeyHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public KeyHandle() : base(true) { }
        protected override bool ReleaseHandle() => BCryptDestroyKey(handle) == 0;
    }

    [DllImport("bcrypt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int BCryptOpenAlgorithmProvider(out ProviderHandle provider, string algorithm, IntPtr implementation, int flags);
    [DllImport("bcrypt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int BCryptSetProperty(ProviderHandle provider, string name, string value, int size, int flags);
    [DllImport("bcrypt.dll")]
    private static extern int BCryptGenerateSymmetricKey(ProviderHandle provider, out KeyHandle key, IntPtr buffer, int bufferSize,
        byte[] secret, int size, int flags);
    [DllImport("bcrypt.dll")]
    private static extern int BCryptEncrypt(KeyHandle key, byte* input, int size, AuthInfo* info, byte* iv, int ivSize,
        byte* output, int capacity, out int written, int flags);
    [DllImport("bcrypt.dll")]
    private static extern int BCryptDecrypt(KeyHandle key, byte* input, int size, AuthInfo* info, byte* iv, int ivSize,
        byte* output, int capacity, out int written, int flags);
    [DllImport("bcrypt.dll")]
    private static extern int BCryptDestroyKey(IntPtr key);
    [DllImport("bcrypt.dll")]
    private static extern int BCryptCloseAlgorithmProvider(IntPtr provider, int flags);
}
