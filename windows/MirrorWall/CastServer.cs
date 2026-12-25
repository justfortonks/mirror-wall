using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MirrorWall.Core;
#if NETFRAMEWORK
using CryptographicOperations = MirrorWall.Core.FrameworkCrypto;
#endif

namespace MirrorWall;

/// <summary>A slot's block on phone-requested pairing, shared by its successive Cast servers.</summary>
internal sealed class RequestPairingCooldown
{
    private readonly object gate = new();
    private long blockedUntil;

    public bool IsBlocked
    {
        get { lock (gate) return Stopwatch.GetTimestamp() < blockedUntil; }
    }

    public void Block()
    {
        lock (gate) blockedUntil = Stopwatch.GetTimestamp() + 300 * Stopwatch.Frequency;
    }
}

/// <summary>
/// Listens on a slot's cast port for Android phones running the Mirror Wall Cast app. The slot lists
/// itself on the network (<c>_mirrorwall._tcp</c>) with a <see cref="DnsServiceAdvertiser"/> of its
/// own, which outlives the server across receiver restarts. A port of the Mac app's CastServer.
///
/// Connections are accepted on the server's own thread and each one is read on a thread of its
/// own; their callbacks run there.
/// </summary>
internal sealed class CastServer
{
    public const string ServiceType = "_mirrorwall._tcp";

    public int Port { get; private set; }
    private readonly Action<CastConnection> onConnection;
    private readonly RequestPairingCooldown requestPairingCooldown;
    private readonly object gate = new();
    // Guarded by `gate`.
    private TcpListener? listener;
    private readonly List<CastConnection> connections = new();
    public const int ConnectionLimit = 8;
    private bool stopped;

    public CastServer(int port, RequestPairingCooldown requestPairingCooldown, Action<CastConnection> onConnection)
    {
        Port = port;
        this.requestPairingCooldown = requestPairingCooldown;
        this.onConnection = onConnection;
    }

    /// <exception cref="SocketException">The port couldn't be opened.</exception>
    public void Start()
    {
        // Both IPv4 and IPv6 where the PC has IPv6.
        var newListener = Socket.OSSupportsIPv6 ? TcpListener.Create(Port) : new TcpListener(IPAddress.Any, Port);
        newListener.Start();
        lock (gate)
        {
            Port = ((IPEndPoint)newListener.LocalEndpoint).Port;
            listener = newListener;
        }
        new Thread(() => AcceptLoop(newListener)) { Name = $"Mirror Wall cast {Port}", IsBackground = true }.Start();
    }

    /// <summary>Stops listening and drops any phone that's connected.</summary>
    public void Stop()
    {
        List<CastConnection> dropped;
        lock (gate)
        {
            if (stopped) return;
            stopped = true;
            listener?.Stop();
            listener = null;
            dropped = connections.ToList();
            connections.Clear();
        }
        foreach (var connection in dropped) connection.Close();
    }

    private void AcceptLoop(TcpListener listener)
    {
        while (true)
        {
            Socket socket;
            try
            {
                socket = listener.AcceptSocket();
            }
            catch (Exception error) when (error is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return; // stopped
            }
            socket.NoDelay = true;
            var connection = new CastConnection(socket, requestPairingCooldown);
            lock (gate)
            {
                if (stopped)
                {
                    socket.Dispose();
                    return;
                }
                // A slot shows one phone; a few more may be saying hello or being turned away at once,
                // but past this many, more connections are dropped unanswered (something on the network
                // flooding the port, not phones).
                if (connections.Count >= ConnectionLimit)
                {
                    socket.Dispose();
                    continue;
                }
                connections.Add(connection);
            }
            connection.OnEnded = () => { lock (gate) connections.Remove(connection); };
            onConnection(connection);
            connection.Start();
        }
    }
}

/// <summary>One phone's connection. Set the callbacks before it starts; they run on its reading thread
/// (<see cref="OnClose"/> on whichever thread ends the connection).
///
/// Once the slot has the phone's hello it calls <see cref="Authenticate"/>, which either leaves the
/// connection as it always was (plain) or runs the secure handshake first, pairing the phone if it's
/// new ("Pairing and encryption" in docs/mirror-wall-cast.md). After a secure handshake every message
/// both ways is sealed; <see cref="OnMessage"/> and <see cref="Send"/> see them unsealed either way.
/// The Mac app's CastConnection.</summary>
internal sealed class CastConnection
{
    /// <summary>A phone pairs within this long of saying hello, or the connection ends.</summary>
    public static readonly TimeSpan PairingTimeLimit = TimeSpan.FromSeconds(150);
    /// <summary>A phone says hello within this long of connecting (the app does at once), or the
    /// connection ends, so a connection that never speaks doesn't hold a place for good.</summary>
    public static readonly TimeSpan HelloTimeLimit = TimeSpan.FromSeconds(10);

    private readonly Socket socket;
    private readonly RequestPairingCooldown requestPairingCooldown;
    private readonly CastReader reader = new(payloadLimit: 64 << 10);
    private readonly object gate = new();
    // Guarded by `gate`.
    private bool ended;
    private bool refusing;
    /// <summary>Sends, one after another, off the caller's thread.</summary>
    private Task sending = Task.CompletedTask;
    /// <summary>The secure handshake under way.</summary>
    private Handshake? handshake;
    private Timer? helloDeadline, pairingDeadline;
    /// <summary>Set once a secure handshake is done: every message both ways is sealed from then on.</summary>
    private CastChannel? sealer;
    // Only on the reading thread once set.
    private CastChannel? opener;
    /// <summary>The reading thread: the phone said hello. Only once: the handshake covers that hello.
    /// Read by the hello time limit's timer too.</summary>
    private volatile bool saidHello;

    private sealed class Handshake
    {
        public required byte[] PhoneKey;
        public required string PhoneKeyText;
        public required byte[] PhoneEphemeral;
        public required ECDiffieHellman Ephemeral;
        public required byte[] Transcript2;
        public required Action<CastAuthentication> Completion;
        /// <summary>Shows the pairing code (any thread), and null hides it again.</summary>
        public required Action<int?> ShowCode;
        public required bool RequestOnlyPairing;
        /// <summary>The code being checked, while pairing.</summary>
        public int? Code;
        public int Round;
        public byte[]? PhoneCommitment;
        public byte[]? Nonce;
        public bool NewlyPaired;
    }

    /// <summary>Each message from the phone.</summary>
    public Action<CastMessage>? OnMessage { get; set; }
    /// <summary>Once, when the connection ends for any reason.</summary>
    public Action? OnClose { get; set; }
    internal Action? OnEnded { get; set; }

    /// <summary>The phone's address, for the log.</summary>
    public string RemoteDescription { get; }

    public CastConnection(Socket socket, RequestPairingCooldown requestPairingCooldown)
    {
        this.socket = socket;
        this.requestPairingCooldown = requestPairingCooldown;
        RemoteDescription = socket.RemoteEndPoint is IPEndPoint endPoint
            ? (endPoint.Address.IsIPv4MappedToIPv6 ? endPoint.Address.MapToIPv4() : endPoint.Address).ToString()
            : "unknown address";
    }

    internal void Start()
    {
        lock (gate)
        {
            if (ended) return;
            helloDeadline = new Timer(_ => { if (!saidHello) Close(); }, null, HelloTimeLimit, Timeout.InfiniteTimeSpan);
        }
        new Thread(ReceiveLoop) { Name = $"Mirror Wall cast phone {RemoteDescription}", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>Applies the decision for the phone's hello, running the handshake and pairing as
    /// needed. <paramref name="completion"/> runs (on the connection's
    /// threads) once the slot can welcome the phone; it never runs if the phone is turned away or
    /// leaves. While pairing, <paramref name="showCode"/> gets the code to show, then null when
    /// pairing is over either way. <paramref name="computerName"/> is what the phone calls this PC
    /// while pairing and in its list. Safe from any thread.</summary>
    public void Authenticate(CastHello hello, CastSecurity.ConnectionDecision decision, bool requirePairing,
        string slotName, string computerName, Action<int?> showCode, Action<CastAuthentication> completion)
    {
        switch (decision)
        {
            case CastSecurity.ConnectionDecision.Plain:
                lock (gate)
                {
                    if (!ended && !refusing) completion(CastAuthentication.Plain);
                }
                return;
            case CastSecurity.ConnectionDecision.PairingRequired:
                Refuse($"{slotName} only takes Android phones paired with it. Update Mirror Wall Cast on this phone, then connect again to pair it.");
                return;
            case CastSecurity.ConnectionDecision.PairedPhoneRequiresEncryption:
                Refuse("This phone is paired, so it only connects encrypted. Update Mirror Wall Cast, or forget the phone in Mirror Wall's Settings and try again.");
                return;
        }
        bool paired = decision == CastSecurity.ConnectionDecision.SecurePaired;
        bool requestOnlyPairing = !requirePairing && !paired;
        if (requestOnlyPairing && requestPairingCooldown.IsBlocked)
        {
            Refuse("Pairing was just cancelled on this computer. Try again in a few minutes.");
            return;
        }
        if (hello.Secure is not { } offer || reader.HelloPayload is not { } helloPayload)
        {
            Close();
            return;
        }
        byte[] phoneKey, phoneEphemeral;
        try
        {
            phoneKey = Convert.FromBase64String(offer.Key);
            phoneEphemeral = Convert.FromBase64String(offer.Ephemeral);
            CastSecurity.PublicKey(phoneKey);
            CastSecurity.PublicKey(phoneEphemeral);
        }
        catch (Exception error) when (error is FormatException or ArgumentNullException or CryptographicException)
        {
            Close();
            return;
        }
        var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] ephemeralPublic = CastSecurity.PublicKeyBytes(ephemeral);
        byte[] transcript1 = CastSecurity.Transcript1(helloPayload, CastIdentity.PublicKey, ephemeralPublic);
        byte[] signature = CastSecurity.Sign(CastIdentity.Key, transcript1);
        var step = new Handshake
        {
            PhoneKey = phoneKey,
            PhoneKeyText = offer.Key,
            PhoneEphemeral = phoneEphemeral,
            Ephemeral = ephemeral,
            Transcript2 = CastSecurity.Transcript2(transcript1, signature),
            Completion = completion,
            ShowCode = showCode,
            RequestOnlyPairing = requestOnlyPairing,
            Code = paired ? null : CastSecurity.NewCode(),
        };
        lock (gate)
        {
            if (ended || refusing)
            {
                ephemeral.Dispose();
                return;
            }
            handshake = step;
            pairingDeadline = new Timer(PairingExpired, null, PairingTimeLimit, Timeout.InfiniteTimeSpan);
            EnqueueLocked(new CastMessage.Secure(new CastSecure
            {
                Key = Convert.ToBase64String(CastIdentity.PublicKey),
                Ephemeral = Convert.ToBase64String(ephemeralPublic),
                Signature = Convert.ToBase64String(signature),
                Paired = paired,
                Computer = computerName,
            }), thenClose: false);
            if (step.Code is int code) showCode(code);
        }
    }

    // Don't keep the code, keys or completion callbacks alive for 150 seconds
    // after a phone has already disconnected or finished pairing.
    private void PairingExpired(object? state)
    {
        lock (gate)
        {
            if (ended || handshake == null) return;
            if (handshake.RequestOnlyPairing) requestPairingCooldown.Block();
            RefuseLocked("Pairing took too long. Connect again to get a new code.");
        }
    }

    /// <summary>Gives up a finished check or replaces a phone that still has a code.</summary>
    public bool MakeWayForNewcomer(bool canReplacePairing)
    {
        lock (gate)
        {
            if (ended || refusing) return true;
            if (!canReplacePairing || handshake?.Code == null) return false;
            RefuseLocked("Another phone took this slot. Connect again to pair.");
            return true;
        }
    }

    /// <summary>The person closed the pairing window. Safe from any thread.</summary>
    public void CancelPairing()
    {
        lock (gate)
        {
            if (ended || handshake?.Code == null) return;
            requestPairingCooldown.Block();
            RefuseLocked("Pairing was cancelled on the computer.");
        }
    }

    /// <summary>Tells the phone it has the slot. Safe from any thread.</summary>
    public void Accept(CastWelcome welcome)
    {
        lock (gate)
        {
            if (ended || refusing) return;
            reader.PayloadLimit = CastReader.MaxPayload;
            EnqueueLocked(new CastMessage.Welcome(welcome), thenClose: false);
        }
    }

    /// <summary>Turns the phone away with a reason it shows, then hangs up. Safe from any thread.</summary>
    public void Refuse(string reason)
    {
        lock (gate)
        {
            if (ended || refusing) return;
            RefuseLocked(reason);
        }
    }

    private void RefuseLocked(string reason)
    {
        refusing = true;
        EndHandshakeLocked();
        EnqueueLocked(new CastMessage.Busy(new CastBusy(reason)), thenClose: true);
    }

    private void EndHandshakeLocked()
    {
        var stopped = handshake;
        handshake = null;
        if (stopped == null) return;
        pairingDeadline?.Dispose();
        pairingDeadline = null;
        if (stopped.Code != null) stopped.ShowCode(null);
        stopped.Ephemeral.Dispose();
    }

    /// <summary>Sends a message to the phone. Safe from any thread.</summary>
    public void Send(CastMessage message)
    {
        lock (gate)
        {
            if (ended || refusing) return;
            EnqueueLocked(message, thenClose: false);
        }
    }

    /// <summary>Sealed here, under the lock, so the sealing counter goes in the order the messages are sent.</summary>
    private void EnqueueLocked(CastMessage message, bool thenClose)
    {
        byte[] bytes = message.Encoded();
        if (sealer != null) bytes = new CastMessage.ComputerSealed(sealer.Seal(bytes)).Encoded();
        sending = sending.ContinueWith(_ => Transmit(bytes, thenClose), TaskScheduler.Default);
    }

    private void Transmit(byte[] bytes, bool thenClose)
    {
        try
        {
            int sent = 0;
            while (sent < bytes.Length) sent += socket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            Close();
            return;
        }
        if (thenClose) Close();
    }

    /// <summary>Hangs up. Safe from any thread.</summary>
    public void Close()
    {
        Action? onClose, onEnded;
        lock (gate)
        {
            if (ended) return;
            ended = true;
            helloDeadline?.Dispose();
            onClose = OnClose;
            onEnded = OnEnded;
            OnMessage = null;
            OnClose = null;
            OnEnded = null;
            EndHandshakeLocked();
            sealer?.Dispose();
        }
        try { socket.Shutdown(SocketShutdown.Both); }
        catch (Exception error) when (error is SocketException or ObjectDisposedException) { }
        // Also ends a read waiting on the reading thread.
        socket.Close();
        onClose?.Invoke();
        onEnded?.Invoke();
    }

    private void ReceiveLoop()
    {
        var buffer = new byte[1 << 20];
        while (true)
        {
            int count;
            try
            {
                count = socket.Receive(buffer);
            }
            catch (Exception error) when (error is SocketException or ObjectDisposedException)
            {
                break;
            }
            if (count == 0) break; // the phone hung up
            bool carryOn = true;
            try
            {
                foreach (var message in reader.Push(buffer.AsSpan(0, count)))
                {
                    carryOn = Handle(message);
                    if (!carryOn) break;
                }
            }
            catch (Exception error) when (error is CastStreamException or CryptographicException)
            {
                carryOn = false;
            }
            if (!carryOn) break;
        }
        Close();
        opener?.Dispose(); // Only the read thread uses it, possibly during Close.
    }

    /// <summary>The reading thread: one message from the phone. False ends the connection.</summary>
    private bool Handle(CastMessage message)
    {
        if (opener != null)
        {
            // Secure: only sealed messages, each opening to one message of a kind the phone sends.
            if (message is not CastMessage.Sealed sealedMessage) return false;
            var inner = CastReader.DecodeMessage(opener.Open(sealedMessage.Data));
            if (inner == null) return true; // a newer message type, sealed: skipped
            if (inner is CastMessage.Bytes or CastMessage.Hello) return false;
            Deliver(inner);
            return true;
        }
        lock (gate)
        {
            if (ended) return false;
            if (refusing) return true;
            if (handshake is { } step) return ContinueHandshakeLocked(step, message);
        }
        if (message is CastMessage.Hello)
        {
            if (saidHello) return false;
            saidHello = true;
            helloDeadline?.Dispose();
        }
        Deliver(message);
        return true;
    }

    private void Deliver(CastMessage message)
    {
        Action<CastMessage>? onMessage;
        lock (gate) onMessage = refusing ? null : OnMessage;
        onMessage?.Invoke(message);
    }

    private bool ContinueHandshakeLocked(Handshake step, CastMessage message)
    {
        switch (message)
        {
            case CastMessage.PairCommit commit when step.Code is int code && commit.Round == step.Round && step.PhoneCommitment == null:
            {
                var nonce = CastSecurity.NewNonce();
                step.PhoneCommitment = commit.Data;
                step.Nonce = nonce;
                EnqueueLocked(new CastMessage.ComputerPairCommit(commit.Round, CastSecurity.Commitment(
                    false, nonce, step.PhoneKey, CastIdentity.PublicKey, commit.Round, CastSecurity.CodeBit(code, commit.Round))), thenClose: false);
                return true;
            }
            case CastMessage.PairReveal reveal when step.Code is int code && reveal.Round == step.Round && step.PhoneCommitment is { } phoneCommitment:
            {
                var expected = CastSecurity.Commitment(true, reveal.Data, step.PhoneKey, CastIdentity.PublicKey, reveal.Round, CastSecurity.CodeBit(code, reveal.Round));
                if (!CryptographicOperations.FixedTimeEquals(expected, phoneCommitment))
                {
                    RefuseLocked("That code doesn't match the one on the computer. Connect again to get a new code.");
                    return true;
                }
                EnqueueLocked(new CastMessage.ComputerPairReveal(reveal.Round, step.Nonce!), thenClose: false);
                step.Round++;
                step.PhoneCommitment = null;
                step.Nonce = null;
                if (step.Round == CastSecurity.CodeRounds)
                {
                    step.Code = null;
                    step.NewlyPaired = true;
                    step.ShowCode(null);
                }
                return true;
            }
            case CastMessage.Proof proof when step.Code == null:
            {
                byte[] shared;
                try
                {
                    if (!CastSecurity.Verify(step.PhoneKey, proof.Data, step.Transcript2)) throw new CryptographicException("not the phone's signature");
                    shared = CastSecurity.SharedSecret(step.Ephemeral, step.PhoneEphemeral);
                }
                catch (CryptographicException)
                {
                    RefuseLocked("This phone couldn't prove who it is. Forget it on the computer and pair it again.");
                    return true;
                }
                var keys = CastSecurity.DeriveSessionKeys(shared, step.Transcript2);
                Array.Clear(shared, 0, shared.Length);
                try
                {
                    sealer = new CastChannel(keys.ComputerToPhone);
                    opener = new CastChannel(keys.PhoneToComputer);
                }
                finally
                {
                    Array.Clear(keys.ComputerToPhone, 0, keys.ComputerToPhone.Length);
                    Array.Clear(keys.PhoneToComputer, 0, keys.PhoneToComputer.Length);
                }
                EndHandshakeLocked();
                step.Completion(new CastAuthentication(true, step.PhoneKeyText, step.NewlyPaired));
                return true;
            }
            default:
                // Anything else (a bye, a message out of turn) ends it.
                return false;
        }
    }
}

/// <summary>
/// Lists a service on the local network with Windows' own mDNS (DNS-SD) responder, dnsapi's
/// DnsServiceRegister (Windows 10 1809 and later), the way the Mac lists it with Bonjour.
///
/// Registering and withdrawing finish in the background, so they're done one at a time: a
/// withdrawal sent while the registration is still going through is lost, which left the name
/// listed for good, and the next registration of the same name then came out as "Name (1)".
/// The native memory they use stays until the last of them has finished.
/// </summary>
internal sealed class DnsServiceAdvertiser : IDisposable
{
    private readonly object gate = new();
    // Guarded by `gate`.
    private IntPtr instance;
    private IntPtr request;
    private GCHandle self;
    /// <summary>Whether the service should be listed.</summary>
    private bool wanted;
    /// <summary>Whether it is listed (or may be), as far as finished calls go.</summary>
    private bool listed;
    /// <summary>What the call in progress will make <see cref="listed"/>, if one is.</summary>
    private bool? inProgress;
    private long inProgressSince;
    private bool disposed;
    private uint? lastStatus;

    // Observe completed native operations, not just the requested state.
    internal bool Confirmed(bool registered)
    {
        lock (gate) return inProgress == null && lastStatus == 0 && listed == registered && wanted == registered;
    }

    internal string Diagnostic
    {
        get { lock (gate) return $"wanted={wanted}, listed={listed}, pending={inProgress}, DNS status={lastStatus}"; }
    }

    /// <summary>Advertisers not yet let go of, so quitting can wait for their withdrawals.</summary>
    private static readonly HashSet<DnsServiceAdvertiser> live = new();

    private DnsServiceAdvertiser(IntPtr instance)
    {
        lock (live) live.Add(this);
        this.instance = instance;
        self = GCHandle.Alloc(this);
        request = Marshal.AllocHGlobal(Marshal.SizeOf<DNS_SERVICE_REGISTER_REQUEST>());
        Marshal.StructureToPtr(new DNS_SERVICE_REGISTER_REQUEST
        {
            Version = DNS_QUERY_REQUEST_VERSION1,
            InterfaceIndex = 0, // every network
            pServiceInstance = instance,
            pRegisterCompletionCallback = CompletionPointer,
            pQueryContext = GCHandle.ToIntPtr(self),
            hCredentials = IntPtr.Zero,
            unicastEnabled = 0,
        }, request, false);
    }

    /// <summary>An advertiser for "<paramref name="name"/>.<paramref name="type"/>.local" on this
    /// PC's <paramref name="port"/>, not yet registered; null if Windows can't do it.</summary>
    public static DnsServiceAdvertiser? Create(string name, string type, int port, string? ips = null)
    {
        try
        {
            // The service name is dot-separated, so a dot in the slot's name becomes a look-alike.
            string serviceName = $"{name.Replace('.', '\u2024')}.{type}.local";
#if NETFRAMEWORK
            string hostName = Environment.MachineName + ".local";
#else
            string hostName = SlotStore.ComputerName is { Length: > 0 } computer ? computer + ".local" : Environment.MachineName + ".local";
#endif
            IntPtr instance = DnsServiceConstructInstance(serviceName, hostName, IntPtr.Zero, IntPtr.Zero,
                (ushort)port, 0, 0, ips == null ? 0u : 1u,
                ips == null ? null : new[] { "ips" }, ips == null ? null : new[] { ips });
            return instance == IntPtr.Zero ? null : new DnsServiceAdvertiser(instance);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null; // older than Windows 10 1809
        }
    }

    /// <summary>Lists the service, or withdraws it. A listing withdrawn while a phone is connected
    /// doesn't affect that phone, which already has the address. Safe from any thread.</summary>
    public void SetRegistered(bool on)
    {
        lock (gate)
        {
            if (disposed) return;
            wanted = on;
            Advance();
        }
    }

    /// <summary>Withdraws the service, and lets go of everything once Windows has.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            wanted = false;
            Advance();
        }
    }

    /// <summary>Waits, up to <paramref name="limit"/>, for every disposed advertiser's withdrawal to
    /// finish. Windows' responder runs outside the app, so a name still listed as the app quits can
    /// stay listed, and the next start's listing would come out as "Name (1)".</summary>
    public static void WaitForWithdrawals(TimeSpan limit)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(limit.TotalSeconds * Stopwatch.Frequency);
        lock (live)
        {
            while (live.Count > 0)
            {
                long left = deadline - Stopwatch.GetTimestamp();
                if (left <= 0) return;
                Monitor.Wait(live, TimeSpan.FromSeconds((double)left / Stopwatch.Frequency));
            }
        }
    }

    /// <summary>Starts the next call, if one is needed and none is in progress, and lets go once
    /// a disposed advertiser has nothing left listed. Call with `gate` held.</summary>
    private void Advance()
    {
        // Don't wait forever on a call Windows never reports back on.
        if (inProgress is bool stuck && Stopwatch.GetTimestamp() - inProgressSince > 10 * Stopwatch.Frequency)
        {
            inProgress = null;
            listed = stuck;
        }
        if (inProgress != null) return;
        if (wanted != listed && instance != IntPtr.Zero)
        {
            uint status = wanted ? DnsServiceRegister(request, IntPtr.Zero) : DnsServiceDeRegister(request, IntPtr.Zero);
            lastStatus = status;
            if (status == DNS_REQUEST_PENDING)
            {
                inProgress = wanted;
                inProgressSince = Stopwatch.GetTimestamp();
                return;
            }
            // Refused outright: a registration that didn't happen, or nothing left to withdraw.
            listed = false;
            if (wanted) wanted = false;
        }
        if (disposed && !listed) Free();
    }

    /// <summary>Call with `gate` held.</summary>
    private void Free()
    {
        lock (live)
        {
            live.Remove(this);
            Monitor.PulseAll(live);
        }
        if (instance != IntPtr.Zero) DnsServiceFreeInstance(instance);
        instance = IntPtr.Zero;
        if (request != IntPtr.Zero) Marshal.FreeHGlobal(request);
        request = IntPtr.Zero;
        if (self.IsAllocated) self.Free();
    }

    /// <summary>Windows' thread: a registration or withdrawal finished.</summary>
    private static void Completed(uint status, IntPtr context, IntPtr completedInstance)
    {
        DnsServiceAdvertiser? advertiser;
        try
        {
            advertiser = context == IntPtr.Zero ? null : GCHandle.FromIntPtr(context).Target as DnsServiceAdvertiser;
        }
        catch (InvalidOperationException)
        {
            return; // already let go of: nothing to do, and throwing here would end the app
        }
        if (advertiser == null) return;
        // `completedInstance` isn't freed: the documentation doesn't say whose it is, and a few
        // hundred bytes per phone connection is a better risk than freeing Windows' own.
        // The next call is made off Windows' thread rather than from inside its callback.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            lock (advertiser.gate)
            {
                if (advertiser.inProgress is not bool done) return;
                advertiser.inProgress = null;
                advertiser.lastStatus = status;
                // A failed registration isn't listed; a failed withdrawal is treated as done,
                // since there's nothing better to try.
                advertiser.listed = done && status == 0;
                // Not retried over and over; the next change of the slot's state tries again.
                if (done && status != 0) advertiser.wanted = false;
                advertiser.Advance();
            }
        });
    }

    // Kept for as long as the app runs, so Windows can always call it back.
    private static readonly DnsServiceRegisterComplete Completion = Completed;
    private static readonly IntPtr CompletionPointer = Marshal.GetFunctionPointerForDelegate(Completion);

    private const uint DNS_QUERY_REQUEST_VERSION1 = 1;
    private const uint DNS_REQUEST_PENDING = 9506;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void DnsServiceRegisterComplete(uint status, IntPtr queryContext, IntPtr instance);

    [StructLayout(LayoutKind.Sequential)]
    private struct DNS_SERVICE_REGISTER_REQUEST
    {
        public uint Version;
        public uint InterfaceIndex;
        public IntPtr pServiceInstance;
        public IntPtr pRegisterCompletionCallback;
        public IntPtr pQueryContext;
        public IntPtr hCredentials;
        public int unicastEnabled;
    }

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr DnsServiceConstructInstance(string pServiceName, string pHostName, IntPtr pIp4, IntPtr pIp6,
        ushort wPort, ushort wPriority, ushort wWeight, uint dwPropertiesCount,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[]? keys,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[]? values);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern void DnsServiceFreeInstance(IntPtr pInstance);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern uint DnsServiceRegister(IntPtr pRequest, IntPtr pCancel);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern uint DnsServiceDeRegister(IntPtr pRequest, IntPtr pCancel);
}
