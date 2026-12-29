using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class NetworkChangesTests
{
    private const string Home = "192.168.1.5";
    private const string Office = "10.0.0.5";

    private static NetworkAdapter Adapter(string id, string address, bool gateway = true) =>
        new(id, id, IsUp: true, IsLoopback: false, HasIPv4Gateway: gateway, [address]);

    private static NetworkSnapshot Snapshot(params NetworkAdapter[] adapters) => new(adapters);

    [Theory]
    [InlineData("Hyper-V")]
    [InlineData("Virtual")]
    [InlineData("WSL")]
    [InlineData("vEthernet")]
    public void ReceiverUsesFirstEligibleAdapterAndItsFirstIPv4(string excluded)
    {
        var network = Snapshot(
            Adapter("down", "10.0.0.1") with { IsUp = false },
            Adapter("loopback", "127.0.0.1") with { IsLoopback = true },
            Adapter("no-gateway", "10.0.0.2", gateway: false),
            Adapter("excluded", "10.0.0.3") with { Description = $"Windows {excluded} adapter" },
            Adapter("wifi", Home) with { IPv4Addresses = [Home, "192.168.1.2", "169.254.1.1"] },
            Adapter("ethernet", Office));

        Assert.Equal(new NetworkAddress("wifi", Home), network.ReceiverAddress);
        Assert.Equal(5, network.Addresses.Count);
        Assert.Contains(new NetworkAddress("no-gateway", "10.0.0.2"), network.Addresses);
        Assert.Contains(new NetworkAddress("excluded", "10.0.0.3"), network.Addresses);
        Assert.Contains(new NetworkAddress("wifi", "192.168.1.2"), network.Addresses);
        Assert.DoesNotContain(new NetworkAddress("wifi", "169.254.1.1"), network.Addresses);
    }

    [Fact]
    public void ReceiverSkipsAGatewayAdapterWithoutAnAddress()
    {
        var snapshot = new NetworkSnapshot([
            new NetworkAdapter("a", "Ethernet", true, false, true, []),
            new NetworkAdapter("b", "Wi-Fi", true, false, true, ["192.168.1.5"]),
        ]);
        Assert.Equal(new NetworkAddress("b", "192.168.1.5"), snapshot.ReceiverAddress);
    }

    [Fact]
    public void ReceiverExclusionsAreCaseSensitive()
    {
        var network = Snapshot(Adapter("wifi", Home) with { Description = "hyper-v virtual wsl VETHERNET" });
        Assert.Equal(new NetworkAddress("wifi", Home), network.ReceiverAddress);
    }

    [Fact]
    public void NewAddressRefreshesOnlyWhenSettled()
    {
        var receiver = new ReceiverNetwork();
        receiver.Launch(Snapshot(Adapter("wifi", Home)));
        var other = Snapshot(Adapter("wifi", Office));
        receiver.Observe(other, 1);

        Assert.True(receiver.IsStale);
        Assert.False(receiver.ShouldRefresh(other, settled: false));
        Assert.True(receiver.ShouldRefresh(other, settled: true));
    }

    [Fact]
    public void LostAddressStaysStaleIfItReturns()
    {
        var receiver = new ReceiverNetwork();
        var home = Snapshot(Adapter("wifi", Home));
        var offline = Snapshot();
        receiver.Launch(home);
        receiver.Observe(offline, 1);

        Assert.True(receiver.IsStale);
        Assert.False(receiver.ShouldRefresh(offline, settled: true));
        receiver.Observe(home, 2);
        Assert.True(receiver.ShouldRefresh(home, settled: true));
    }

    [Fact]
    public void OfflineLaunchRefreshesWhenOnline()
    {
        var receiver = new ReceiverNetwork();
        var offline = Snapshot();
        receiver.Launch(offline);
        receiver.Observe(offline, 1);
        Assert.False(receiver.IsStale);

        var home = Snapshot(Adapter("wifi", Home));
        receiver.Observe(home, 2);
        Assert.True(receiver.ShouldRefresh(home, settled: true));
    }

    [Fact]
    public void AddressAloneIsNotEnoughWhenTheGatewayArrivesLater()
    {
        var receiver = new ReceiverNetwork();
        var settling = new NetworkSettling();
        receiver.Launch(Snapshot());
        var withoutGateway = Snapshot(Adapter("wifi", Home, gateway: false));
        receiver.Observe(withoutGateway, 1);
        Assert.False(receiver.IsStale);
        Assert.Null(withoutGateway.ReceiverAddress);
        Assert.False(settling.Observe(withoutGateway, 1));
        Assert.True(settling.Observe(withoutGateway, 2.5));
        Assert.False(receiver.ShouldRefresh(withoutGateway, settled: true));

        var withGateway = Snapshot(Adapter("wifi", Home));
        receiver.Observe(withGateway, 3);
        Assert.False(receiver.ShouldRefresh(withGateway, settling.Observe(withGateway, 3)));
        Assert.True(receiver.ShouldRefresh(withGateway, settling.Observe(withGateway, 4.5)));
    }

    [Theory]
    [InlineData("VPN Virtual Adapter")]
    [InlineData("Ethernet dock")]
    public void AddingAnAdapterKeepsTheLaunchAddress(string description)
    {
        var receiver = new ReceiverNetwork();
        var wifi = Adapter("wifi", Home);
        receiver.Launch(Snapshot(wifi));
        var added = Snapshot(Adapter("added", Office) with { Description = description }, wifi);
        receiver.Observe(added, 1);

        Assert.False(receiver.ShouldRefresh(added, settled: true));
    }

    [Fact]
    public void RemovingAnUnusedDockAddressKeepsTheLaunchAddress()
    {
        var receiver = new ReceiverNetwork();
        var wifi = Adapter("wifi", Home);
        receiver.Launch(Snapshot(wifi, Adapter("dock", Office)));
        var undocked = Snapshot(wifi);
        receiver.Observe(undocked, 1);

        Assert.False(receiver.ShouldRefresh(undocked, settled: true));
    }

    [Fact]
    public void SameIPOnADifferentAdapterIsANewAddress()
    {
        var receiver = new ReceiverNetwork();
        receiver.Launch(Snapshot(Adapter("wifi", Home)));
        var moved = Snapshot(Adapter("ethernet", Home));
        receiver.Observe(moved, 1);

        Assert.True(receiver.ShouldRefresh(moved, settled: true));
    }

    [Fact]
    public void AChangeRestartsTheSettlingClockEvenIfTheOldAddressReturns()
    {
        var settling = new NetworkSettling();
        var home = Snapshot(Adapter("wifi", Home));
        Assert.False(settling.Observe(home, 0));
        Assert.False(settling.Observe(Snapshot(), 0.5));
        Assert.False(settling.Observe(home, 1));
        Assert.False(settling.Observe(home, 2.49));
        Assert.True(settling.Observe(Snapshot(Adapter("wifi", Home)), 2.5));
    }

    [Fact]
    public void SettlingAfterStartupDoesNotRelist()
    {
        var listing = new ListingNetwork();
        Assert.False(listing.Observe(Snapshot(Adapter("wifi", Home)), settled: false));
        Assert.False(listing.Observe(Snapshot(Adapter("wifi", Home)), settled: true));
    }

    [Fact]
    public void ASettledAddressChangeRelistsOnce()
    {
        var listing = new ListingNetwork();
        var other = Snapshot(Adapter("wifi", Office));
        Assert.False(listing.Observe(Snapshot(Adapter("wifi", Home)), settled: false));
        Assert.False(listing.Observe(other, settled: false));
        Assert.True(listing.Observe(other, settled: true));
        Assert.False(listing.Observe(other, settled: true));
    }

    [Fact]
    public void ComingOnlineAfterAnOfflineStartRelists()
    {
        var listing = new ListingNetwork();
        Assert.False(listing.Observe(Snapshot(), settled: false));
        Assert.True(listing.Observe(Snapshot(Adapter("wifi", Home)), settled: true));
    }

    [Fact]
    public void TheSameAddressAfterASettledLossRelists()
    {
        var listing = new ListingNetwork();
        var home = Snapshot(Adapter("wifi", Home));
        Assert.False(listing.Observe(home, settled: false));
        Assert.False(listing.Observe(home, settled: true));
        Assert.False(listing.Observe(Snapshot(), settled: true));
        Assert.True(listing.Observe(home, settled: true));
    }

    [Fact]
    public void AnUnsettledFlapBackToTheBaselineDoesNotRelist()
    {
        var listing = new ListingNetwork();
        var home = Snapshot(Adapter("wifi", Home));
        Assert.False(listing.Observe(home, settled: false));
        Assert.False(listing.Observe(Snapshot(), settled: false));
        Assert.False(listing.Observe(home, settled: true));
    }

    [Fact]
    public void StalenessSurvivesWhileBusyAndClearsOnRelaunch()
    {
        var receiver = new ReceiverNetwork();
        receiver.Launch(Snapshot(Adapter("wifi", Home)));
        var other = Snapshot(Adapter("wifi", Office));
        receiver.Observe(other, 1);

        // A busy slot sees the changes but leaves the receiver running.
        receiver.Observe(other, 2.5);
        receiver.Observe(other, 4);
        Assert.True(receiver.ShouldRefresh(other, settled: true));
        receiver.Launch(other);
        receiver.Observe(other, 5);
        Assert.False(receiver.IsStale);
    }

    [Fact]
    public void ReadStartedBeforeLaunchCannotConfirmTheLaunchAddress()
    {
        var receiver = new ReceiverNetwork();
        var wifi = Adapter("wifi", Home);
        var before = Snapshot(wifi);
        var after = Snapshot(Adapter("dock", Office), wifi);
        receiver.Launch(before, launchedAt: 2);
        receiver.Observe(before, 1);
        Assert.False(receiver.IsStale);

        receiver.Observe(after, 3);
        Assert.True(receiver.ShouldRefresh(after, settled: true));
        receiver.Launch(after, launchedAt: 4);
        receiver.Observe(after, 5);
        Assert.False(receiver.IsStale);
    }
}
