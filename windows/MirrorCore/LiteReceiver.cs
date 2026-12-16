using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MirrorWall.Core;

/// <summary>One identity per app launch, shared by all replacement receivers.</summary>
public sealed class LiteReceiver(string? computer)
{
    public string Name { get; } = ReceiverName(computer);
    public string DeviceId { get; } = NewDeviceId();
    public string Pin { get; private set; } = NewPin();
    private int failures;

    public static string ReceiverName(string? computer)
    {
        const string prefix = "Mirror Wall - ";
        var name = new StringBuilder(prefix);
        int bytes = Encoding.UTF8.GetByteCount(prefix);
        foreach (string scalar in Scalars(string.IsNullOrWhiteSpace(computer) ? "Computer" : computer!.Trim()))
        {
            bytes += Encoding.UTF8.GetByteCount(scalar);
            if (bytes > 50) break;
            name.Append(scalar);
        }
        return name.ToString();
    }

    // Framework has no Rune. Keep pairs intact and replace isolated surrogates as EnumerateRunes does.
    internal static IEnumerable<string> Scalars(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsSurrogatePair(text, i))
            {
                yield return text.Substring(i, 2);
                i++;
            }
            else yield return char.IsSurrogate(text[i]) ? "\uFFFD" : text[i].ToString();
        }
    }

    private static string NewDeviceId()
    {
        byte[] mac = new byte[6];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(mac);
        mac[0] = (byte)((mac[0] & 0xfc) | 2);
        return BitConverter.ToString(mac).Replace('-', ':');
    }

    internal static string FormatPin(int value) => value.ToString("D4", CultureInfo.InvariantCulture);
    private static string NewPin()
    {
        using var random = RandomNumberGenerator.Create();
        byte[] bytes = new byte[2];
        // Six equally likely values per PIN. Reject the incomplete seventh range.
        int value;
        do
        {
            random.GetBytes(bytes);
            value = BitConverter.ToUInt16(bytes, 0);
        } while (value >= 60_000);
        return FormatPin(value % 10_000);
    }

    /// <summary>True means restart with the new password. A second client must never interrupt a stream.</summary>
    public bool AuthenticationFailed(bool mirroring)
    {
        if (mirroring || ++failures < 5) return false;
        failures = 0;
        string old = Pin;
        do Pin = NewPin(); while (Pin == old);
        return true;
    }

    public string[] Arguments(int port, int rtp) =>
    [
        "-n", Name, "-nh", "-p", port.ToString(CultureInfo.InvariantCulture), "-m", DeviceId,
        "-vsync", "no", "-as", "0", "-d", "1", "-fps", "30", "-nc", "no", "-pw", Pin,
        "-vrtp", FormattableString.Invariant($"config-interval=1 ! udpsink sync=false host=127.0.0.1 port={rtp}")
    ];

    // The Windows receiver patch reads GetCommandLineW with CommandLineToArgvW.
    // Quote every argument, doubling backslashes before literal and closing quotes.
    internal static string CommandLine(IEnumerable<string> arguments)
    {
        var line = new StringBuilder();
        foreach (string argument in arguments)
        {
            if (line.Length != 0) line.Append(' ');
            line.Append('"');
            int slashes = 0;
            foreach (char c in argument)
            {
                if (c == '\\') { slashes++; continue; }
                line.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            line.Append('\\', slashes * 2).Append('"');
        }
        return line.ToString();
    }

    public static int BasePort(Func<int, bool> available)
    {
        for (int port = 8310; port <= 8390; port += 10)
            if (available(port) && available(port + 1) && available(port + 2)) return port;
        throw new InvalidOperationException("No free AirPlay ports.");
    }
}
