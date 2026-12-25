using System.Security.Cryptography;
using System.Text;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

/// <summary>Pairing and encryption against fixed test values. The Mac (CastSecurityTests.swift) and
/// Android (CastSecurityTest.kt) tests use the same values, so the three apps agree byte for byte.</summary>
public class CastSecurityTests
{
    private static byte[] Hex(string text) => Enumerable.Range(0, text.Length / 2)
        .Select(i => Convert.ToByte(text.Substring(2 * i, 2), 16)).ToArray();

    private static readonly byte[] PhoneStatic = Hex("04bd7c73b88b2e9b4ceda62022b2da8be13193a5b56edc26e7df7842e24cd0b5eb0605ada7bda83ac6a2b80d7e314040fa47ff16b83bac85cedb014451bb7ce71a");
    private static readonly byte[] ComputerStaticPrivate = Hex("0a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f9");
    private static readonly byte[] ComputerStatic = Hex("04160b0615159ebbdf7fd4b1194d42b2986c6b2cccad799521b8b326292b6419b393a20e124ad2a56ecea74f8dae84d8d91d0f5ac4a33f221226d1681cd12552ca");
    private static readonly byte[] PhoneEphemeralPrivate = Hex("3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f8091a2b");
    private static readonly byte[] PhoneEphemeral = Hex("04d4e95bc5425dc08b0a8cc533b88484b4ae8b47394b5dabfb952ddd0c70b64c4df075e7aef6442ff15fde787a01dae0ce23efcac388ab0615af08b68b19007a5a");
    private static readonly byte[] ComputerEphemeralPrivate = Hex("5a6b7c8d9eafb0c1d2e3f405162738495a6b7c8d9eafb0c1d2e3f40516273849");
    private static readonly byte[] ComputerEphemeral = Hex("040132b87429f06441e250ca72618ab444279ff4f25f9a7e989e0161deaeae06e06feb1e62948c423902653dbf92296a86b781bf9b8121186eb086501787c1ecd0");
    private static readonly byte[] HelloBytes = Encoding.UTF8.GetBytes("""{"protocol":2,"name":"HC50","model":"Zebra HC50","deviceID":"android-test"}""");
    private static readonly byte[] Th1 = Hex("1550153c87ce3dd6e6b501a9201fbbeb8cce936f38885615411b843f9498478e");
    private static readonly byte[] ComputerSignature = Hex("3046022100d28a5476a03a6bec1af2b21a4f572c3bf207babf8eed73379a71fae682dc544f022100a1d344a83e61193c9faa25af6ffeebd351baf2c510389bceec5966c55423d3d2");
    private static readonly byte[] Th2 = Hex("c82cd5a3d2e105c5b19fa5377ce1b3f750c0f7f39c20cb0d6bc934d8606695a4");
    private static readonly byte[] PhoneSignature = Hex("3046022100b3e576dbafdb13c3247b6e058361cc9ef872c99626bee3601752ca310c2a361f0221008d17f20cd98f767de46cbf7299f3d140210e1e8104a5a373d1424e1b025a7bfe");
    private static readonly byte[] Shared = Hex("d8ec2df5e0704e49ce936d31226f41cb9f4fbadae8fc40bcf21a65142eef4ddf");
    private static readonly byte[] PhoneToComputer = Hex("685fd9a840e77270b28b95f1a20d091f760b35c97ad44d2afd35246cafff04ae");
    private static readonly byte[] ComputerToPhone = Hex("300082a504bcbdf7ad35435f3d8bfa743ce389ea413f37337795853b1e963ad4");

    private static ECParameters PrivateParameters(byte[] scalar, byte[] publicKey)
    {
        var parameters = CastSecurity.PublicKey(publicKey);
        parameters.D = scalar;
        return parameters;
    }

    [Fact]
    public void KeysTravelAsUncompressedPoints()
    {
        using var key = ECDsa.Create(PrivateParameters(ComputerStaticPrivate, ComputerStatic));
        Assert.Equal(ComputerStatic, CastSecurity.PublicKeyBytes(key));
        var bad = (byte[])PhoneStatic.Clone();
        bad[64] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => CastSecurity.PublicKey(bad));
        Assert.ThrowsAny<CryptographicException>(() => CastSecurity.PublicKey(PhoneStatic.Take(33).ToArray()));
        using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = CastSecurity.PublicKeyBytes(fresh);
        Assert.Equal(bytes, CastSecurity.PublicKeyBytes(CastSecurity.PublicKey(bytes)));
    }

    [Fact]
    public void MatchesTheTranscripts()
    {
        Assert.Equal(Th1, CastSecurity.Transcript1(HelloBytes, ComputerStatic, ComputerEphemeral));
        Assert.Equal(Th2, CastSecurity.Transcript2(Th1, ComputerSignature));
    }

    [Fact]
    public void ChecksSignatures()
    {
        Assert.True(CastSecurity.Verify(ComputerStatic, ComputerSignature, Th1));
        Assert.True(CastSecurity.Verify(PhoneStatic, PhoneSignature, Th2));
        Assert.False(CastSecurity.Verify(PhoneStatic, ComputerSignature, Th1));
        Assert.False(CastSecurity.Verify(ComputerStatic, ComputerSignature, Th2));
        Assert.False(CastSecurity.Verify(ComputerStatic, [1, 2, 3], Th1));
        using var key = ECDsa.Create(PrivateParameters(ComputerStaticPrivate, ComputerStatic));
        Assert.True(CastSecurity.Verify(ComputerStatic, CastSecurity.Sign(key, Th1), Th1));
    }

    [Fact]
    public void AgreesOnTheSessionKeys()
    {
        using var phone = ECDiffieHellman.Create(PrivateParameters(PhoneEphemeralPrivate, PhoneEphemeral));
        using var computer = ECDiffieHellman.Create(PrivateParameters(ComputerEphemeralPrivate, ComputerEphemeral));
        Assert.Equal(Shared, CastSecurity.SharedSecret(phone, ComputerEphemeral));
        Assert.Equal(Shared, CastSecurity.SharedSecret(computer, PhoneEphemeral));
        var keys = CastSecurity.DeriveSessionKeys(Shared, Th2);
        Assert.Equal(PhoneToComputer, keys.PhoneToComputer);
        Assert.Equal(ComputerToPhone, keys.ComputerToPhone);
    }

    [Fact]
    public void SealsAndOpensMessages()
    {
        var welcome = Hex("810000002a7b22736c6f74223a224d6972726f722057616c6c2031222c226d61784672616d6552617465223a33307d");
        Assert.Equal(welcome, new CastMessage.Welcome(new CastWelcome("Mirror Wall 1", 30, protocol: null)).Encoded());
        using var toPhone = new CastChannel(ComputerToPhone);
        Assert.Equal(
            Hex("fadba6610489645d542b9aaea03640cee12d35afff8262b3b6878b034085ceeb5305dc01bf49bbfe4358b40ff644818cd9c5e3515620adef5808d486d69f61"),
            toPhone.Seal(welcome));
        using var fromPhone = new CastChannel(PhoneToComputer);
        var heartbeat = new CastMessage.Heartbeat().Encoded();
        Assert.Equal(heartbeat, fromPhone.Open(Hex("053a559643550b60a0edff5195a79f183b327779b7")));
        Assert.Equal(heartbeat, fromPhone.Open(Hex("cb0897f03cd6aacf9cbbb92936aec7c4b830c24a65")));
        // The same message again (a replay) doesn't open: the counter has moved on.
        Assert.ThrowsAny<CryptographicException>(() => fromPhone.Open(Hex("cb0897f03cd6aacf9cbbb92936aec7c4b830c24a65")));
        var tampered = Hex("053a559643550b60a0edff5195a79f183b327779b7");
        tampered[0] ^= 1;
        using var fresh = new CastChannel(PhoneToComputer);
        Assert.ThrowsAny<CryptographicException>(() => fresh.Open(tampered));
    }

    [Fact]
    public void CommitsToTheCode()
    {
        var bits = string.Concat(Enumerable.Range(0, CastSecurity.CodeRounds).Select(round => CastSecurity.CodeBit(123456, round)));
        Assert.Equal("00000010010001111000", bits);
        Assert.Equal(
            Hex("5c037b88df1f8bbccf76c8aaa20ec0e63fce738eb5d0a2b14a433a4df548d662"),
            CastSecurity.Commitment(true, Hex("00112233445566778899aabbccddeeff"), PhoneStatic, ComputerStatic, 0, 0));
        Assert.Equal(
            Hex("f0b3dde62edc5b41ca267f83f9011c51b81f981ae0926f13ce69b35cb82577b8"),
            CastSecurity.Commitment(false, Hex("ffeeddccbbaa99887766554433221100"), PhoneStatic, ComputerStatic, 5, 0));
        Assert.Equal("000 042", CastSecurity.FormatCode(42));
        Assert.Equal("mirrorwall://pair?code=000042", CastSecurity.PairLink(42));
    }

    [Fact]
    public void ReaderKeepsTheHelloAsSentAndRoundTripsTheNewMessages()
    {
        var reader = new CastReader();
        var message = new byte[5 + HelloBytes.Length];
        message[0] = (byte)CastMessageType.Hello;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(1), (uint)HelloBytes.Length);
        HelloBytes.CopyTo(message, 5);
        reader.Push(message);
        Assert.Equal(HelloBytes, reader.HelloPayload);

        var messages = new List<CastMessage>
        {
            new CastMessage.Hello(new CastHello("HC50", "Zebra HC50", "d", 2)
            {
                Secure = new CastHelloSecure { Key = "a", Ephemeral = "b", Require = true, Known = ["c"] },
            }),
            new CastMessage.Secure(new CastSecure { Key = "k", Ephemeral = "e", Signature = "s", Paired = false, Computer = "Studio PC" }),
            new CastMessage.PairCommit(3, Enumerable.Repeat((byte)7, 32).ToArray()),
            new CastMessage.ComputerPairCommit(3, Enumerable.Repeat((byte)8, 32).ToArray()),
            new CastMessage.PairReveal(3, Enumerable.Repeat((byte)9, 16).ToArray()),
            new CastMessage.ComputerPairReveal(3, Enumerable.Repeat((byte)10, 16).ToArray()),
            new CastMessage.Proof(PhoneSignature),
            new CastMessage.Sealed(Enumerable.Repeat((byte)1, 21).ToArray()),
            new CastMessage.ComputerSealed(Enumerable.Repeat((byte)2, 30).ToArray()),
        };
        Assert.Equal(messages, new CastReader().Push(messages.SelectMany(m => m.Encoded()).ToArray()));
        Assert.NotEqual<CastMessage>(new CastMessage.PairCommit(3, new byte[32]), new CastMessage.ComputerPairCommit(3, new byte[32]));
        Assert.Equal(new CastMessage.Heartbeat(), CastReader.DecodeMessage(new CastMessage.Heartbeat().Encoded()));
        Assert.Throws<CastStreamException>(() => new CastReader().Push(new byte[] { 0x09, 0, 0, 0, 2, 0, 1 }));
    }

    [Fact]
    public void AnOlderHelloHasNoKeys()
    {
        var json = Encoding.UTF8.GetString(new CastMessage.Hello(new CastHello("a", "b", "c")).Encoded().Skip(5).ToArray());
        Assert.DoesNotContain("secure", json);
    }
}
