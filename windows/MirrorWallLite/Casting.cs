using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using MirrorWall.Core;

namespace MirrorWall;

public partial class LiteWindow
{
    // Slot ownership and the pairing prompt live on the dispatcher. Only the
    // accepted phone may feed the renderer on its TCP reading thread.
    private CastServer? server;
    private DnsServiceAdvertiser? listing;
    private CastConnection? pairing;
    private volatile CastConnection? casting;
    private ulong? pendingPing;
    private string? advertisedIps;
    private bool? listingRequested;

    private void StartCast()
    {
        if (server != null) return;
        _ = CastIdentity.PublicKey; // Generate once, before accepting any connections.
        server = new CastServer(0, new RequestPairingCooldown(), AttachPhone);
        server.Start();
        NetworkChange.NetworkAddressChanged += AddressesChanged;
        UpdateAddresses();
    }

    private static string LocalAddresses()
    {
        var addresses = new List<string>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var unicast in adapter.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                    string text = address.ToString();
                    if (text.StartsWith("169.254.", StringComparison.Ordinal) || addresses.Contains(text)) continue;
                    if (addresses.Sum(a => a.Length + 1) + text.Length > 200) return string.Join(",", addresses);
                    addresses.Add(text);
                }
            }
        }
        catch (NetworkInformationException) { } // Discovery also provides host addresses.
        return string.Join(",", addresses);
    }

    private void AddressesChanged(object sender, EventArgs args) => Dispatcher.InvokeAsync(UpdateAddresses);

    private void UpdateAddresses()
    {
        if (server == null) return;
        string ips = LocalAddresses();
        if (listing != null && advertisedIps == ips) return;
        if (listing != null)
        {
            listing.Dispose();
            DnsServiceAdvertiser.WaitForWithdrawals(TimeSpan.FromSeconds(2));
        }
        advertisedIps = ips;
        listing = DnsServiceAdvertiser.Create(identity.Name, CastServer.ServiceType, server.Port, ips);
        listingRequested = null;
        UpdateListing();
    }

    private void UpdateListing()
    {
        if (listing == null || listingRequested == connection.Waiting) return;
        listingRequested = connection.Waiting;
        listing.SetRegistered(connection.Waiting);
    }

    private void StopCast()
    {
        NetworkChange.NetworkAddressChanged -= AddressesChanged;
        pairing = casting = null;
        ClearPrompt();
        listing?.Dispose();
        server?.Stop();
        server = null;
        DnsServiceAdvertiser.WaitForWithdrawals(TimeSpan.FromSeconds(5));
        listing = null;
    }

    private void AttachPhone(CastConnection phone)
    {
        if (selfTest && phone.RemoteDescription != IPAddress.Loopback.ToString())
        {
            phone.Close();
            return;
        }
        phone.OnClose = () => Dispatcher.InvokeAsync(() => PhoneLeft(phone));
        phone.OnMessage = message =>
        {
            if (message is CastMessage.Hello hello)
            {
                // Install the handshake before the reader can process another
                // message, including one in the same TCP read as hello.
                try { Dispatcher.Invoke(() => Hello(phone, hello.Info)); }
                catch (OperationCanceledException) { phone.Close(); }
                return;
            }
            if (phone != casting) { phone.Close(); return; }
            switch (message)
            {
                case CastMessage.Log or CastMessage.Orientation:
                    return; // Lite has neither a phone log nor a phone frame.
                case CastMessage.Video video:
                    var units = CastProtocol.AnnexBNalUnits(video.AccessUnit);
                    if (CastProtocol.Codec(units) == VideoCodec.Hevc) { phone.Close(); return; }
                    lock (streamGate)
                    {
                        if (phone != casting || units.Count == 0) return;
                        int run = generation;
                        try { Render(new VideoFrame(units, CastProtocol.RtpTimestamp(video.CaptureMicros)), run); }
                        catch (Exception error)
                        {
                            Dispatcher.InvokeAsync(() => { if (run == generation) Fail(error.Message); });
                        }
                    }
                    return;
                case CastMessage.Bye:
                    phone.Close();
                    return;
                default:
                    Dispatcher.InvokeAsync(() => ControlMessage(phone, message));
                    return;
            }
        };
    }

    private void Hello(CastConnection phone, CastHello hello)
    {
        if (server == null || stopped) { phone.Close(); return; }
        if (casting != null || !connection.Waiting)
        {
            phone.Refuse(BusyReason());
            return;
        }
        if (pairing is { } pending)
        {
            if (!pending.MakeWayForNewcomer(canReplacePairing: false))
            {
                phone.Refuse($"{identity.Name} is pairing with another phone. Try again in a minute.");
                return;
            }
            ClearPrompt();
        }
        pairing = phone;
        string name = string.IsNullOrWhiteSpace(hello.Name) ? "Android phone" : hello.Name;
        var empty = new HashSet<string>();
        var decision = CastSecurity.DecideConnection(hello, requirePairing: true, empty, empty, "");
        try
        {
            phone.Authenticate(hello, decision, true, identity.Name, Environment.MachineName,
                code => Dispatcher.InvokeAsync(() =>
                {
                    if (pairing != phone) return;
                    if (code is int value)
                    {
                        PairHeading.Text = $"Pair {name}";
                        PairDigits.Text = CastSecurity.FormatCode(value);
                    }
                    else ClearPrompt();
                    Refresh();
                }),
                result => Dispatcher.InvokeAsync(() =>
                {
                    if (pairing != phone) return;
                    pairing = null;
                    ClearPrompt();
                    if (!result.Secure || !connection.Waiting) { phone.Refuse(BusyReason()); return; }
                    StopReceiver();
                    connection.CastConnected(name, Clock.Now);
                    pendingPing = null;
                    casting = phone;
                    Refresh();
                    try { phone.Accept(new CastWelcome(identity.Name, 30, sharpPicture: false)); }
                    catch (CryptographicException) { phone.Close(); }
                }));
        }
        catch (CryptographicException) { phone.Close(); }
    }

    private string BusyReason() =>
        $"{identity.Name} is showing {(casting == null ? connection.Phone : null) ?? "another phone"}.";

    private void ClearPrompt()
    {
        PairHeading.Text = PairDigits.Text = "";
    }

    private void ControlMessage(CastConnection phone, CastMessage message)
    {
        if (phone != casting) return;
        switch (message)
        {
            case CastMessage.Paused or CastMessage.Resumed:
                connection.CastPaused(message is CastMessage.Paused, Clock.Now);
                Refresh();
                break;
            case CastMessage.Heartbeat:
                connection.CastHeartbeat(Clock.Now);
                ulong ping = (ulong)Stopwatch.GetTimestamp();
                pendingPing = ping;
                try { phone.Send(new CastMessage.Ping(ping)); }
                catch (CryptographicException) { phone.Close(); }
                break;
            case CastMessage.Pong pong when pong.Value == pendingPing:
                pendingPing = null;
                connection.CastHeartbeat(Clock.Now, pong: true);
                break;
        }
    }

    private void PhoneLeft(CastConnection phone)
    {
        if (pairing == phone)
        {
            pairing = null;
            ClearPrompt();
            Refresh();
        }
        if (casting != phone) return;
        casting = null;
        StartReceiver(true);
    }
}
