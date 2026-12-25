using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
#if NETFRAMEWORK
using AesGcm = MirrorWall.Core.CngGcm;
using KeySet = System.Collections.Generic.ISet<string>;
#else
using KeySet = System.Collections.Generic.IReadOnlySet<string>;
#endif

namespace MirrorWall.Core;

/// <summary>
/// Pairing and encryption for Mirror Wall Cast ("Pairing and encryption" in
/// docs/mirror-wall-cast.md). A port of the Mac app's CastSecurity; the tests hold the Mac, Windows
/// and Android apps to the same test values.
///
/// Keys are P-256. A public key travels as its 65-byte uncompressed point; signatures are ECDSA with
/// SHA-256 in DER; the session keys come from ECDH of the two one-time keys, through HKDF-SHA256;
/// messages are sealed with AES-256-GCM.
/// </summary>
public static class CastSecurity
{
    /// <summary>A pairing code is 0 to 999999, shown as six digits; it's checked one bit a round.</summary>
    public const int CodeLimit = 1_000_000;
    public const int CodeRounds = 20;
    public const int NonceSize = 16;
    public const int CommitmentSize = 32;

    public enum ConnectionDecision
    {
        Plain,
        SecurePaired,
        SecureUnpaired,
        PairingRequired,
        PairedPhoneRequiresEncryption,
    }

    /// <summary>A saved key or device ID keeps the connection encrypted. Only recognition on both
    /// sides lets the phone skip the code; it still has to prove it holds the saved key.</summary>
    public static ConnectionDecision DecideConnection(CastHello hello, bool requirePairing, KeySet pairedKeys,
        KeySet pairedDeviceIds, string computerFingerprint)
    {
        bool knownDevice = pairedDeviceIds.Contains(hello.DeviceId);
        if (hello.Protocol < 2 || hello.Secure is not { } offer)
        {
            if (requirePairing) return ConnectionDecision.PairingRequired;
            if (knownDevice) return ConnectionDecision.PairedPhoneRequiresEncryption;
            return ConnectionDecision.Plain;
        }
        bool held = pairedKeys.Contains(offer.Key);
        if (!requirePairing && offer.Require != true && !held && !knownDevice) return ConnectionDecision.Plain;
        return held && offer.Known?.Contains(computerFingerprint) == true
            ? ConnectionDecision.SecurePaired : ConnectionDecision.SecureUnpaired;
    }

    private static readonly byte[] TranscriptLabel = Encoding.ASCII.GetBytes("Mirror Wall Cast secure 1");
    private static readonly byte[] KeysLabel = Encoding.ASCII.GetBytes("Mirror Wall Cast keys 1");
    private static readonly byte[] PhoneLabel = Encoding.ASCII.GetBytes("Mirror Wall Cast pair phone");
    private static readonly byte[] ComputerLabel = Encoding.ASCII.GetBytes("Mirror Wall Cast pair computer");

    // P-256: y² = x³ - 3x + b over p.
    private static readonly BigInteger P = BigInteger.Parse("0ffffffff00000001000000000000000000000000ffffffffffffffffffffffff", System.Globalization.NumberStyles.HexNumber);
    private static readonly BigInteger B = BigInteger.Parse("05ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b", System.Globalization.NumberStyles.HexNumber);

    /// <summary>The 65-byte uncompressed point: 0x04, x, y.</summary>
    public static byte[] PublicKeyBytes(ECParameters parameters)
    {
        var bytes = new byte[65];
        bytes[0] = 4;
        Pad(parameters.Q.X!).CopyTo(bytes, 1);
        Pad(parameters.Q.Y!).CopyTo(bytes, 33);
        return bytes;
    }

    public static byte[] PublicKeyBytes(ECDsa key) => PublicKeyBytes(key.ExportParameters(false));

    public static byte[] PublicKeyBytes(ECDiffieHellman key) => PublicKeyBytes(key.ExportParameters(false));

    /// <summary>The point in a 65-byte uncompressed public key.</summary>
    /// <exception cref="CryptographicException">It isn't a point on P-256.</exception>
    public static ECParameters PublicKey(byte[] bytes)
    {
        if (bytes.Length != 65 || bytes[0] != 4) throw new CryptographicException("not a P-256 key");
#if NETFRAMEWORK
        var x = new BigInteger(bytes.Skip(1).Take(32).Reverse().Append((byte)0).ToArray());
        var y = new BigInteger(bytes.Skip(33).Reverse().Append((byte)0).ToArray());
#else
        var x = new BigInteger(bytes.AsSpan(1, 32), isUnsigned: true, isBigEndian: true);
        var y = new BigInteger(bytes.AsSpan(33, 32), isUnsigned: true, isBigEndian: true);
#endif
        if (x >= P || y >= P) throw new CryptographicException("not a P-256 key");
        var right = BigInteger.ModPow(x, 3, P) - 3 * x + B;
        right = ((right % P) + P) % P;
        if (BigInteger.ModPow(y, 2, P) != right) throw new CryptographicException("not a P-256 key");
        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = bytes.AsSpan(1, 32).ToArray(), Y = bytes.AsSpan(33, 32).ToArray() },
        };
    }

    /// <summary>What the computer signs: the hello exactly as the phone sent it, and the computer's two keys.</summary>
    public static byte[] Transcript1(ReadOnlySpan<byte> hello, byte[] computerKey, byte[] computerEphemeral) =>
        Sha256(TranscriptLabel, Length(hello.Length), hello.ToArray(), computerKey, computerEphemeral);

    /// <summary>What the phone signs, and the session keys' salt: the first transcript and the computer's signature.</summary>
    public static byte[] Transcript2(byte[] transcript1, byte[] computerSignature) =>
        Sha256(transcript1, Length(computerSignature.Length), computerSignature);

    /// <summary>An ECDSA signature (DER) over <paramref name="data"/>.</summary>
    public static byte[] Sign(ECDsa key, byte[] data) =>
#if NETFRAMEWORK
        FrameworkCrypto.ToDer(key.SignData(data, HashAlgorithmName.SHA256));
#else
        key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
#endif

    /// <summary>Whether <paramref name="signature"/> (DER) is <paramref name="key"/>'s over
    /// <paramref name="data"/>. False for anything malformed.</summary>
    public static bool Verify(byte[] key, byte[] signature, byte[] data)
    {
        try
        {
            using var ecdsa = ECDsa.Create(PublicKey(key));
#if NETFRAMEWORK
            return ecdsa.VerifyData(data, FrameworkCrypto.FromDer(signature), HashAlgorithmName.SHA256);
#else
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
#endif
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>ECDH: the shared point's x coordinate, 32 bytes.</summary>
    public static byte[] SharedSecret(ECDiffieHellman own, byte[] other)
    {
        using var peer = ECDiffieHellman.Create(PublicKey(other));
#if NETFRAMEWORK
        return FrameworkCrypto.RawSecret((ECDiffieHellmanCng)own, (ECDiffieHellmanCng)peer);
#else
        return own.DeriveRawSecretAgreement(peer.PublicKey);
#endif
    }

    public sealed record SessionKeys(byte[] PhoneToComputer, byte[] ComputerToPhone);

    public static SessionKeys DeriveSessionKeys(byte[] sharedSecret, byte[] transcript2)
    {
#if NETFRAMEWORK
        return FrameworkCrypto.Hkdf(sharedSecret, transcript2, KeysLabel);
#else
        var keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, 64, transcript2, KeysLabel);
        return new SessionKeys(keys[..32], keys[32..]);
#endif
    }

    /// <summary>The bit of the pairing code checked in <paramref name="round"/> (0 to 19, lowest bit first).</summary>
    public static byte CodeBit(int code, int round) => (byte)((code >> round) & 1);

    /// <summary>One side's commitment to a bit of the code, binding both long-term keys.</summary>
    public static byte[] Commitment(bool fromPhone, byte[] nonce, byte[] phoneKey, byte[] computerKey, int round, byte bit)
    {
        var label = fromPhone ? PhoneLabel : ComputerLabel;
        var message = new byte[label.Length + phoneKey.Length + computerKey.Length + 2];
        label.CopyTo(message, 0);
        phoneKey.CopyTo(message, label.Length);
        computerKey.CopyTo(message, label.Length + phoneKey.Length);
        message[message.Length - 2] = (byte)round;
        message[message.Length - 1] = bit;
#if NETFRAMEWORK
        using var hmac = new HMACSHA256(nonce);
        return hmac.ComputeHash(message);
#else
        return HMACSHA256.HashData(nonce, message);
#endif
    }

#if NETFRAMEWORK
    public static byte[] NewNonce()
    {
        using var random = RandomNumberGenerator.Create();
        var nonce = new byte[NonceSize];
        random.GetBytes(nonce);
        return nonce;
    }

    public static int NewCode()
    {
        using var random = RandomNumberGenerator.Create();
        var bytes = new byte[4];
        int code;
        // Rejection sampling from 20 bits, including leading zeroes.
        do
        {
            random.GetBytes(bytes);
            code = BitConverter.ToInt32(bytes, 0) & 0xfffff;
        } while (code >= CodeLimit);
        return code;
    }
#else
    public static byte[] NewNonce() => RandomNumberGenerator.GetBytes(NonceSize);

    /// <summary>A new pairing code, 0 to 999999.</summary>
    public static int NewCode() => RandomNumberGenerator.GetInt32(CodeLimit);
#endif

    /// <summary>The code as shown: six digits in two groups, "012 345".</summary>
    public static string FormatCode(int code)
    {
        string digits = code.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        return digits.Insert(3, " ");
    }

    /// <summary>What the pairing window's QR code says; Mirror Wall Cast scans it instead of the code being typed.</summary>
    public static string PairLink(int code) =>
        "mirrorwall://pair?code=" + code.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A short ID for a computer's key, so the phone can say which computers it knows.</summary>
    public static byte[] Fingerprint(byte[] key) => Sha256(key).AsSpan(0, 8).ToArray();

    private static byte[] Sha256(params byte[][] parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts) hash.AppendData(part);
        return hash.GetHashAndReset();
    }

    private static byte[] Length(int count)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)count);
        return bytes;
    }

    private static byte[] Pad(byte[] value)
    {
        if (value.Length == 32) return value;
        var padded = new byte[32];
        value.AsSpan(Math.Max(0, value.Length - 32)).CopyTo(padded.AsSpan(Math.Max(0, 32 - value.Length)));
        return padded;
    }
}

/// <summary>Seals or opens one direction's messages: AES-256-GCM, the nonce counting up from 0.
/// Not thread-safe: one thread per direction.</summary>
public sealed class CastChannel : IDisposable
{
    private readonly AesGcm aes;
    private ulong counter;

    public CastChannel(byte[] key) => aes = new AesGcm(key, 16);

    public byte[] Seal(ReadOnlySpan<byte> plain)
    {
        var sealedBytes = new byte[plain.Length + 16];
        aes.Encrypt(NextNonce(), plain, sealedBytes.AsSpan(0, plain.Length), sealedBytes.AsSpan(plain.Length));
        return sealedBytes;
    }

    /// <exception cref="CryptographicException">The message was changed, replayed or isn't from the other side.</exception>
    public byte[] Open(ReadOnlySpan<byte> sealedBytes)
    {
        if (sealedBytes.Length < 16) throw new CryptographicException("too short");
        var plain = new byte[sealedBytes.Length - 16];
        aes.Decrypt(NextNonce(), sealedBytes.Slice(0, plain.Length), sealedBytes.Slice(plain.Length), plain);
        return plain;
    }

    private byte[] NextNonce()
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter++);
        return nonce;
    }

    public void Dispose() => aes.Dispose();
}
