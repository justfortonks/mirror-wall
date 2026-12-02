namespace MirrorWall.Core;

/// <summary>The link in the QR code a slot shows for Android phones: <c>mirrorwall://connect?host=…&amp;host=…
/// &amp;port=7450&amp;name=…</c>. It only says where the slot is (the same thing as typing the address into
/// Mirror Wall Cast), with every address this computer has so the phone can pick the one it can reach.
/// See "QR code" in docs/mirror-wall-cast.md.</summary>
public static class ConnectLink
{
    public static string Url(IEnumerable<string> hosts, int port, string name)
    {
        var query = hosts.Select(h => "host=" + Uri.EscapeDataString(h)).ToList();
        query.Add($"port={port}");
        query.Add("name=" + Uri.EscapeDataString(name));
        return "mirrorwall://connect?" + string.Join("&", query);
    }
}
