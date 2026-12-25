using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MirrorWall.Core;

namespace MirrorWall;

public partial class LiteWindow
{
    private sealed class CheckFailed(string description) : Exception(description);

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new CheckFailed(description);
    }

    private async void RunSelfTest()
    {
        if (!selfTest || stopped) return;
        try
        {
            TestLog.Write("Receiver ready. Checking Cast registration.");
            Require(listing != null, "DnsServiceConstructInstance did not create a Cast listing.");
            int port = server!.Port;
            await Task.Run(() => ExerciseCast(port));
            TestLog.Write("Recording synthetic frames.");
            try { MediaSelfTest.Record(temp!, TestLog.Write); }
            catch (Exception error) { throw new CheckFailed("Synthetic recording failed. " + error.Message); }
            Require(receiver?.Running == true, "Receiver exited during media test.");

            // Quit while a connection is pairing. Exercise the normal Stop
            // path and observe both the live socket and the responder's callback.
            using var pending = new TestPhone(port);
            await Task.Run(() => pending.Hello());
            await Task.Run(() => WaitFor("final pairing prompt", () => Pairing.IsVisible));
            var service = listing!;
            Stop();
            Require(service.Confirmed(false), "Cast withdrawal on quit failed. " + service.Diagnostic);
            pending.ExpectClosed();
            using var probe = new TcpClient();
            try
            {
                probe.Connect(IPAddress.Loopback, port);
                throw new CheckFailed("Cast listener still accepts connections after Stop.");
            }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionRefused) { }
            TestLog.Write("Cast self-test passed. Phone, listener and listing closed.");
            Passed = true;
        }
        catch (Exception error)
        {
            // No raw messages, keys, codes, phone names or exception text from input.
            var cause = error.GetBaseException();
            TestLog.Write(cause is CheckFailed ? cause.Message :
                $"Self-test failed in {cause.TargetSite?.Name} ({cause.GetType().Name}, HRESULT 0x{cause.HResult:X8}).");
        }
        if (IsLoaded) Close();
    }

    // The phone runs off the dispatcher so Lite handles real TCP data and renders
    // as usual. Poll only UI observations, never the server's handshake state.
    private void WaitFor(string stage, Func<bool> condition, int seconds = 12)
    {
        double until = Clock.Now + seconds;
        while (Clock.Now < until)
        {
            if (Dispatcher.Invoke(condition)) return;
            Thread.Sleep(25);
        }
        throw new CheckFailed(Dispatcher.Invoke(() =>
            $"Timed out waiting for {stage}. State={connection.State}, socket={socketReady}, AirPlay={advertised}, Cast={listing?.Diagnostic}."));
    }

    // In-process only. App.OnStartup requires --self-test AND
    // MIRRORWALL_LITE_SELFTEST_LOG. No network message enables or exposes this.
    private int DisplayedCode()
    {
        if (!selfTest) throw new InvalidOperationException();
        WaitFor("visible pairing code", () => Pairing.IsVisible && !Standby.IsVisible && PairHeading.Text == "Pair Test Android");
        string text = Dispatcher.Invoke(() => PairDigits.Text);
        if (text.Length != 7 || text[3] != ' ' || !int.TryParse(text.Remove(3, 1), out int code)
            || CastSecurity.FormatCode(code) != text) throw new CheckFailed("Incorrect pairing code format.");
        return code;
    }

    private void ExerciseCast(int port)
    {
        WaitFor("Cast registration", () => listing?.Confirmed(true) == true);
        TestLog.Write("Cast registered. Checking withdrawal and busy with a simulated iPhone connection.");
        Dispatcher.Invoke(() => ApplyReceiverEvent(new UxPlayEvent.ClientConnecting("Test iPhone", "", "")));
        WaitFor("Cast withdrawal for iPhone", () => listing?.Confirmed(false) == true);
        using (var other = new TestPhone(port))
        {
            other.SendHello();
            other.Busy($"{identity.Name} is showing Test iPhone.");
        }
        Dispatcher.Invoke(() => ApplyReceiverEvent(new UxPlayEvent.OpenConnections(0)));
        WaitFor("restart after simulated iPhone", () => receiver?.Running == true && socketReady &&
            advertised && connection.Waiting && listing?.Confirmed(true) == true);
        TestLog.Write("Checking legacy refusal, wrong order and pairing contention.");
        using (var legacy = new TestPhone(port))
        {
            legacy.Send(new CastMessage.Hello(new CastHello("Old", "", "")));
            legacy.Busy($"{identity.Name} only takes Android phones paired with it. Update Mirror Wall Cast on this phone, then connect again to pair it.");
        }
        WaitFor("legacy close", () => pairing == null);
        using (var early = new TestPhone(port))
        {
            early.Hello();
            DisplayedCode();
            using var other = new TestPhone(port);
            other.SendHello();
            other.Busy($"{identity.Name} is pairing with another phone. Try again in a minute.");
            early.Send(new CastMessage.Proof(new byte[] { 1 }));
            early.ExpectClosed();
        }
        WaitFor("out-of-order close", () => pairing == null && Standby.IsVisible && PairDigits.Text.Length == 0);
        TestLog.Write("Checking refusal of incorrect code.");
        using (var wrong = new TestPhone(port))
        {
            wrong.Hello();
            wrong.Pair(DisplayedCode() ^ 1, expectMismatch: true);
        }
        WaitFor("wrong code close", () => pairing == null && Standby.IsVisible && PairDigits.Text.Length == 0);

        using var phone = new TestPhone(port);
        TestLog.Write("Checking signed secure offer, 20 rounds, proof and sealed welcome.");
        phone.Hello();
        phone.Pair(DisplayedCode());
        phone.Prove(identity.Name);
        WaitFor("Cast withdrawal and AirPlay stop", () => listing?.Confirmed(false) == true &&
            receiver == null && connection.State == LiteState.Connecting && connection.Phone == "Test Android");
        TestLog.Write("Cast withdrawn and AirPlay stopped. Checking busy response.");
        using (var other = new TestPhone(port))
        {
            other.SendHello();
            other.Busy($"{identity.Name} is showing another phone.");
        }
        TestLog.Write("Streaming sealed log, orientation and red H.264 frames.");
        phone.Seal(new CastMessage.Log(new byte[128 * 1024]));
        phone.Seal(new CastMessage.Orientation(1));
        phone.Seal(new CastMessage.Video(1_000_000, MediaSelfTest.RedSample()));
        phone.Seal(new CastMessage.Video(1_033_333, MediaSelfTest.RedSample()));
        WaitFor("live red picture", () => connection.State == LiteState.Live && Video.IsVisible && Video.Source != null);
        WaitFor("second frame at 90 kHz", () =>
        {
            var picture = renderer.CurrentPicture();
            try { return picture?.RtpTimestamp == 92_999u; }
            finally { picture?.Release(); }
        });
        Dispatcher.Invoke(() =>
        {
            try { MediaSelfTest.CheckPicture(renderer); }
            catch (InvalidDataException error) { throw new CheckFailed(error.Message); }
        });
        TestLog.Write("Decoded red bitmap from Cast. Checking pause, resume, ping and bye.");
        phone.Seal(new CastMessage.Paused());
        WaitFor("pause", () => connection.State == LiteState.Paused && Paused.IsVisible);
        phone.Seal(new CastMessage.Resumed());
        WaitFor("resume", () => connection.State == LiteState.Live);
        phone.Seal(new CastMessage.Heartbeat());
        var ping = phone.Open<CastMessage.Ping>();
        phone.Seal(new CastMessage.Pong(ping.Value));
        phone.Seal(new CastMessage.Bye());
        phone.ExpectClosed();
        WaitFor("receiver restart and Cast re-registration", () => receiver?.Running == true && socketReady &&
            advertised && connection.State == LiteState.Disconnected && Standby.IsVisible && !connection.HasPicture &&
            listing?.Confirmed(true) == true);
        TestLog.Write("Phone left. Waiting screen, new AirPlay receiver and Cast listing restored.");
        TestLog.Write("Reconnecting with the same key and device ID. Checking fresh pairing and heartbeat timeout.");
        using var again = new TestPhone(port, phone);
        again.Hello();
        again.Pair(DisplayedCode());
        again.Prove(identity.Name);
        again.Seal(new CastMessage.Heartbeat());
        var nextPing = again.Open<CastMessage.Ping>();
        double sent = Clock.Now;
        again.Seal(new CastMessage.Pong(nextPing.Value));
        WaitFor("second Cast withdrawal", () => listing?.Confirmed(false) == true);
        WaitFor("ten seconds of silence", () => casting == null, 15);
        Require(Clock.Now - sent >= 10, "Silent connection dropped too early.");
        again.ExpectClosed();
        WaitFor("restart after silence", () => receiver?.Running == true && socketReady && advertised &&
            connection.Waiting && listing?.Confirmed(true) == true);
        TestLog.Write("Silent phone disconnected and both listings restored.");
    }

    private sealed class TestPhone : IDisposable
    {
        private readonly TcpClient client = new() { NoDelay = true, ReceiveTimeout = 8000, SendTimeout = 8000 };
        private readonly NetworkStream stream;
        private readonly ECDsa signing;
        private readonly List<string> known = [];
        private readonly bool ownsKey;
        private readonly ECDiffieHellman ephemeral = new ECDiffieHellmanCng(256);
        private readonly byte[] phoneKey;
        private readonly CastReader reader = new();
        private readonly Queue<CastMessage> replies = new();
        private byte[] computerKey = [], computerEphemeral = [], transcript = [];
        private CastChannel? sender, receiver;

        public TestPhone(int port, TestPhone? reconnecting = null)
        {
            ownsKey = reconnecting == null;
            signing = reconnecting?.signing ?? new ECDsaCng(256);
            if (reconnecting != null)
                known.Add(Convert.ToBase64String(CastSecurity.Fingerprint(reconnecting.computerKey)));
            phoneKey = CastSecurity.PublicKeyBytes(signing);
            client.Connect(IPAddress.Loopback, port);
            stream = client.GetStream();
        }

        public void Dispose()
        {
            client.Close();
            sender?.Dispose();
            receiver?.Dispose();
            if (ownsKey) signing.Dispose();
            ephemeral.Dispose();
        }

        public byte[] Send(CastMessage message)
        {
            byte[] bytes = message.Encoded();
            stream.Write(bytes, 0, bytes.Length);
            return bytes;
        }

        private T Read<T>() where T : CastMessage
        {
            var bytes = new byte[4096];
            while (replies.Count == 0)
            {
                int count = stream.Read(bytes, 0, bytes.Length);
                Require(count > 0, $"Connection closed awaiting {typeof(T).Name}.");
                foreach (var reply in reader.Push(bytes.AsSpan(0, count))) replies.Enqueue(reply);
            }
            var message = replies.Dequeue();
            return message as T ?? throw new CheckFailed($"Expected {typeof(T).Name}, got {message.GetType().Name}.");
        }

        public void ExpectClosed()
        {
            Require(replies.Count == 0 && stream.ReadByte() == -1, "Expected phone connection to close.");
        }

        public void Busy(string reason)
        {
            Require(Read<CastMessage.Busy>().Info.Reason == reason, "Wrong busy reason.");
            ExpectClosed();
        }

        public byte[] SendHello() => Send(new CastMessage.Hello(new CastHello("Test Android", "Test", "test", 3)
        {
            Secure = new CastHelloSecure
            {
                Key = Convert.ToBase64String(phoneKey),
                Ephemeral = Convert.ToBase64String(CastSecurity.PublicKeyBytes(ephemeral)),
                Known = known,
            },
        }));

        public void Hello()
        {
            var hello = SendHello();
            var answer = Read<CastMessage.Secure>().Info;
            Require(!answer.Paired, "Lite skipped pairing.");
            computerKey = Convert.FromBase64String(answer.Key);
            computerEphemeral = Convert.FromBase64String(answer.Ephemeral);
            var signature = Convert.FromBase64String(answer.Signature);
            var first = CastSecurity.Transcript1(hello.AsSpan(5), computerKey, computerEphemeral);
            Require(CastSecurity.Verify(computerKey, signature, first), "Computer signature failed.");
            transcript = CastSecurity.Transcript2(first, signature);
        }

        public void Pair(int code, bool expectMismatch = false)
        {
            for (int i = 0; i < 20; i++)
            {
                byte bit = CastSecurity.CodeBit(code, i);
                var nonce = CastSecurity.NewNonce();
                Send(new CastMessage.PairCommit(i, CastSecurity.Commitment(true, nonce, phoneKey, computerKey, i, bit)));
                var commit = Read<CastMessage.ComputerPairCommit>();
                Send(new CastMessage.PairReveal(i, nonce));
                if (expectMismatch)
                {
                    Busy("That code doesn't match the one on the computer. Connect again to get a new code.");
                    return;
                }
                var reveal = Read<CastMessage.ComputerPairReveal>();
                var expected = CastSecurity.Commitment(false, reveal.Data, phoneKey, computerKey, i, bit);
                Require(commit.Round == i && reveal.Round == i && expected.SequenceEqual(commit.Data),
                    $"Computer commitment failed at round {i}.");
            }
        }

        public void Prove(string slot)
        {
            Send(new CastMessage.Proof(CastSecurity.Sign(signing, transcript)));
            var secret = CastSecurity.SharedSecret(ephemeral, computerEphemeral);
            var keys = CastSecurity.DeriveSessionKeys(secret, transcript);
            sender = new CastChannel(keys.PhoneToComputer);
            receiver = new CastChannel(keys.ComputerToPhone);
            var welcome = Open<CastMessage.Welcome>().Info;
            Require(welcome == new CastWelcome(slot, 30, false), "Wrong slot, protocol or video settings.");
        }

        public void Seal(CastMessage message) => Send(new CastMessage.Sealed(sender!.Seal(message.Encoded())));

        public T Open<T>() where T : CastMessage =>
            CastReader.DecodeMessage(receiver!.Open(Read<CastMessage.ComputerSealed>().Data)) as T
                ?? throw new CheckFailed($"Expected sealed {typeof(T).Name}.");
    }
}
