using System.Security.Cryptography;
#if !NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
#endif
using MirrorWall.Core;

namespace MirrorWall;

#if NETFRAMEWORK
// Lite generates a new identity for this launch and never saves phones or their IDs.
internal static class CastIdentity
{
    public static ECDsa Key { get; } = new ECDsaCng(256);
    public static byte[] PublicKey { get; } = CastSecurity.PublicKeyBytes(Key);
}
#else
/// <summary>
/// This PC's long-term Mirror Wall Cast key: paired phones know the PC by it, and it signs every
/// secure connection. Made the first time it's needed and kept in
/// %APPDATA%\Mirror Wall\cast-identity.key, in the user's own profile. The Mac app's CastIdentity.
/// </summary>
internal static class CastIdentity
{
    private static readonly Lazy<ECDsa> LazyKey = new(Load);

    public static ECDsa Key => LazyKey.Value;
    public static byte[] PublicKey { get; } = CastSecurity.PublicKeyBytes(Key);
    /// <summary>The fingerprint phones list in their hello's <c>known</c> when they're paired with this PC.</summary>
    public static string Fingerprint { get; } = Convert.ToBase64String(CastSecurity.Fingerprint(PublicKey));

    private static string FilePath => Path.Combine(AppPaths.Data, "cast-identity.key");

    private static ECDsa Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var saved = ECDsa.Create();
                saved.ImportPkcs8PrivateKey(File.ReadAllBytes(FilePath), out _);
                return saved;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // A damaged key is replaced; phones paired with it pair again.
        }
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllBytes(FilePath, key.ExportPkcs8PrivateKey());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Without a saved key, phones paired this session pair again after a restart.
        }
        return key;
    }
}

/// <summary>An Android phone paired with this PC (Settings › Phones › Android phones).</summary>
public sealed record PairedPhone(string Key, string Name, string Model, string DeviceId, DateTime PairedAt);

/// <summary>The pairing setting and the saved keys and device IDs of paired Android phones.</summary>
internal sealed record CastTrust(bool RequirePairing, IReadOnlySet<string> PairedKeys, IReadOnlySet<string> PairedDeviceIds)
{
    public static CastTrust None { get; } = new(false, new HashSet<string>(), new HashSet<string>());

    public CastSecurity.ConnectionDecision DecideConnection(CastHello hello) =>
        CastSecurity.DecideConnection(hello, RequirePairing, PairedKeys, PairedDeviceIds, CastIdentity.Fingerprint);
}

#endif

/// <summary>How a phone's connection turned out once it said hello: plain (as before pairing
/// existed), or secure with a phone that proved it holds <see cref="PhoneKey"/>.</summary>
internal sealed record CastAuthentication(bool Secure, string? PhoneKey, bool NewlyPaired)
{
    public static CastAuthentication Plain { get; } = new(false, null, false);
}

#if !NETFRAMEWORK
/// <summary>What the pairing window shows for one phone, and how to cancel it.</summary>
internal sealed record CastPairingPrompt(string PhoneName, string PhoneModel, int Code, Action Cancel);

/// <summary>The window a slot shows while an Android phone pairs: the code as a QR code to scan with
/// Mirror Wall Cast, and the six digits under it to type instead. It closes when pairing ends.</summary>
internal sealed class CastPairingWindow : Window
{
    private Action? cancelled;

    public CastPairingWindow(string phoneName, string phoneModel, string slotName, int code, Action onCancel)
    {
        cancelled = onCancel;
        Title = $"Pair {phoneName}";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;

        var panel = new StackPanel { Margin = new Thickness(22), Width = 340 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Pair {phoneName} with {slotName}",
            FontWeight = FontWeights.SemiBold,
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "On the phone, tap Scan QR Code in Mirror Wall Cast and point it here.",
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        });
        if (QrCodeImage.Make(CastSecurity.PairLink(code)) is { } image)
        {
            var picture = new Image { Source = image, Width = 240, Height = 240, Margin = new Thickness(0, 12, 0, 12) };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
            System.Windows.Automation.AutomationProperties.SetName(picture, "Pairing QR code");
            panel.Children.Add(picture);
        }
        panel.Children.Add(new TextBlock
        {
            Text = "Can't scan it? Type this code on the phone instead:",
            Foreground = Brushes.Gray,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        });
        panel.Children.Add(new TextBox
        {
            Text = CastSecurity.FormatCode(code),
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 32,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"{(phoneModel.Length == 0 ? "Android phone" : phoneModel)}. Pair only a phone you have in your hand. Once paired, it connects without a code, encrypted.",
            Foreground = Brushes.Gray,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        });
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close();
        panel.Children.Add(cancel);
        Content = panel;
        Closed += (_, _) =>
        {
            var action = cancelled;
            cancelled = null;
            action?.Invoke();
        };
    }

    /// <summary>Closes the window without cancelling: pairing finished or the phone left.</summary>
    public void Dismiss()
    {
        cancelled = null;
        Close();
    }
}
#endif
