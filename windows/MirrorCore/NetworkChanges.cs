using System.Collections.Frozen;

namespace MirrorWall.Core;

public sealed record NetworkAdapter(string Id, string Description, bool IsUp, bool IsLoopback,
    bool HasIPv4Gateway, IReadOnlyList<string> IPv4Addresses);

public sealed record NetworkAddress(string AdapterId, string Address);

public sealed class NetworkSnapshot
{
    private static readonly string[] ReceiverExclusions = ["Hyper-V", "Virtual", "WSL", "vEthernet"];
    private readonly HashSet<NetworkAddress> linkLocalAddresses = new();

    public NetworkAddress? ReceiverAddress { get; }
    public IReadOnlySet<NetworkAddress> Addresses { get; }

    public NetworkSnapshot(IEnumerable<NetworkAdapter> adapters)
    {
        var active = adapters.Where(adapter => adapter.IsUp && !adapter.IsLoopback).ToList();
        var receiverAdapter = active.FirstOrDefault(adapter => adapter.HasIPv4Gateway
            && adapter.IPv4Addresses.Count > 0
            && !ReceiverExclusions.Any(word => adapter.Description.Contains(word, StringComparison.Ordinal)));
        if (receiverAdapter?.IPv4Addresses.FirstOrDefault() is { } receiverAddress)
            ReceiverAddress = new NetworkAddress(receiverAdapter.Id, receiverAddress);

        var addresses = new HashSet<NetworkAddress>();
        foreach (var adapter in active)
        {
            foreach (string address in adapter.IPv4Addresses)
            {
                var entry = new NetworkAddress(adapter.Id, address);
                if (address.StartsWith("169.254.", StringComparison.Ordinal)) linkLocalAddresses.Add(entry);
                else addresses.Add(entry);
            }
        }
        Addresses = addresses.ToFrozenSet();
    }

    public bool Matches(NetworkSnapshot other) => ReceiverAddress == other.ReceiverAddress && Addresses.SetEquals(other.Addresses);

    internal bool Contains(NetworkAddress address) => Addresses.Contains(address) || linkLocalAddresses.Contains(address);
}

/// <summary>Waits for the same network to be seen twice, at least a moment apart.</summary>
public sealed class NetworkSettling
{
    public const double Delay = 1.5;
    private NetworkSnapshot? previous;
    private double unchangedSince;

    public bool Observe(NetworkSnapshot snapshot, double now)
    {
        if (previous == null || !previous.Matches(snapshot))
        {
            previous = snapshot;
            unchangedSince = now;
        }
        return now - unchangedSince >= Delay;
    }

    public void Reset() => previous = null;
}

/// <summary>Records the addresses seen at startup and asks for a new listing after a settled change.</summary>
public sealed class ListingNetwork
{
    private IReadOnlySet<NetworkAddress>? addresses;

    public bool Observe(NetworkSnapshot snapshot, bool settled)
    {
        if (addresses == null)
        {
            addresses = snapshot.Addresses;
            return false;
        }
        if (!settled || addresses.SetEquals(snapshot.Addresses)) return false;
        addresses = snapshot.Addresses;
        return addresses.Count > 0;
    }
}

/// <summary>Once an interface has gone away, uxplay needs a fresh start even if its address comes back.</summary>
public sealed class ReceiverNetwork
{
    public NetworkAddress? LaunchAddress { get; private set; }
    public bool IsStale { get; private set; }
    private double? verifyLaunch;

    public void Launch(NetworkSnapshot? snapshot, double? launchedAt = null)
    {
        LaunchAddress = snapshot?.ReceiverAddress;
        IsStale = false;
        verifyLaunch = launchedAt;
    }

    public void Observe(NetworkSnapshot snapshot, double observedAt)
    {
        // An address change across the launch can mean uxplay chose a different adapter than the
        // last read predicted. Check once with a read that began after launch.
        if (verifyLaunch is double launchedAt && observedAt >= launchedAt)
        {
            IsStale |= LaunchAddress != snapshot.ReceiverAddress;
            verifyLaunch = null;
        }
        if (LaunchAddress is { } address)
        {
            // Uxplay can pick a link-local address, which isn't in the usable addresses set.
            IsStale |= !snapshot.Contains(address);
        }
        else
        {
            IsStale |= snapshot.ReceiverAddress != null;
        }
    }

    public bool ShouldRefresh(NetworkSnapshot? snapshot, bool settled) => IsStale && settled && snapshot?.ReceiverAddress != null;
}
