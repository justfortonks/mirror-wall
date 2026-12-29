using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>Reads the PC's network off the UI thread and shares the results on the dispatcher.</summary>
internal sealed class NetworkMonitor : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly DispatcherTimer poll;
    private readonly DispatcherTimer retry;
    private readonly NetworkSettling settling = new();
    private readonly ListingNetwork listingNetwork = new();
    private readonly TaskCompletionSource initialRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool reading;
    private bool readAgain;
    private bool disposed;
    private bool settled;
    private int observedVersion;
    private int networkVersion;

    public Task WhenRead => initialRead.Task;
    public NetworkSnapshot? Latest { get; private set; }
    public bool IsSettled => settled && observedVersion == Volatile.Read(ref networkVersion);
    public IReadOnlyList<string> DisplayAddresses { get; private set; } = [];
    public event Action<NetworkSnapshot, double, bool>? Observed;
    public event Action? AddressesChanged;

    public NetworkMonitor(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(15) };
        retry = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(NetworkSettling.Delay) };
        poll.Tick += (_, _) => RequestRead();
        retry.Tick += (_, _) => RequestRead();
        try
        {
            NetworkChange.NetworkAddressChanged += AddressChanged;
            NetworkChange.NetworkAvailabilityChanged += AvailabilityChanged;
        }
        catch (NetworkInformationException)
        {
            // If Windows can't start its notifications, polling still follows the network.
        }
        poll.Start();
        RequestRead();
    }

    private void AddressChanged(object? sender, EventArgs e) => NetworkChanged();
    private void AvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => NetworkChanged();

    private void NetworkChanged()
    {
        Interlocked.Increment(ref networkVersion);
        dispatcher.BeginInvoke(RequestRead);
    }

    /// <summary>Also called after a receiver starts, to check the address it could have seen.</summary>
    public void RequestRead()
    {
        if (disposed) return;
        retry.Stop();
        if (reading)
        {
            readAgain = true;
            return;
        }
        reading = true;
        _ = Task.Run(() =>
        {
            int version = Volatile.Read(ref networkVersion);
            double began = Clock.Now;
            try
            {
                var adapters = ComputerAddress.ReadAdapters();
                var snapshot = new NetworkSnapshot(adapters.Select(adapter => adapter.Network));
                var addresses = ComputerAddress.IPv4(adapters);
                dispatcher.BeginInvoke(() => Publish(snapshot, began, version, addresses));
            }
            catch (Exception error)
            {
                // A failed read doesn't say the interfaces went away. Try again soon.
                Trace.TraceWarning($"Couldn't read the network adapters: {error}");
                dispatcher.BeginInvoke(() => Publish(null, began, version, []));
            }
        });
    }

    private void Publish(NetworkSnapshot? snapshot, double began, int version, IReadOnlyList<string> addresses)
    {
        if (disposed) return;
        if (snapshot == null)
        {
            settling.Reset();
            settled = false;
        }
        else
        {
            Latest = snapshot;
            observedVersion = version;
            settled = settling.Observe(snapshot, began);
            bool relist = listingNetwork.Observe(snapshot, IsSettled);
            if (!DisplayAddresses.SequenceEqual(addresses))
            {
                DisplayAddresses = addresses;
                AddressesChanged?.Invoke();
            }
            Observed?.Invoke(snapshot, began, relist);
        }
        initialRead.TrySetResult();
        reading = false;
        if (readAgain)
        {
            readAgain = false;
            RequestRead();
        }
        else if (!IsSettled && !disposed) retry.Start();
    }

    public void Dispose()
    {
        disposed = true;
        NetworkChange.NetworkAddressChanged -= AddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= AvailabilityChanged;
        poll.Stop();
        retry.Stop();
        initialRead.TrySetResult();
    }
}

internal static class ComputerAddress
{
    internal sealed record Adapter(NetworkAdapter Network, bool IsTunnel);

    public static List<Adapter> ReadAdapters()
    {
        var adapters = new List<Adapter>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            bool up = network.OperationalStatus == OperationalStatus.Up;
            bool loopback = network.NetworkInterfaceType == NetworkInterfaceType.Loopback;
            bool tunnel = network.NetworkInterfaceType == NetworkInterfaceType.Tunnel;
            var properties = up && !loopback ? network.GetIPProperties() : null;
            bool gateway = properties?.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) == true;
            var addresses = properties?.UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(u => u.Address.ToString()).ToArray() ?? [];
            adapters.Add(new Adapter(new NetworkAdapter(network.Id, network.Description, up, loopback, gateway, addresses), tunnel));
        }
        return adapters;
    }

    /// <summary>Addresses of networks that lead somewhere (those with a gateway) first, then others such
    /// as a Mobile Hotspot's. Skips loopback, link-local (169.254.x.x) and tunnels.</summary>
    public static List<string> IPv4(IReadOnlyList<Adapter> adapters) => adapters
        .Where(adapter => adapter.Network.IsUp && !adapter.Network.IsLoopback && !adapter.IsTunnel)
        .OrderByDescending(adapter => adapter.Network.HasIPv4Gateway)
        .SelectMany(adapter => adapter.Network.IPv4Addresses)
        .Where(address => !address.StartsWith("169.254.", StringComparison.Ordinal))
        .Distinct().ToList();
}
