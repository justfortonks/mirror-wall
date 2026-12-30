using System.Text.Json.Serialization;

namespace MirrorWall.Core;

// What the Stage shows and where: phones, windows and cameras, placed by one of the automatic
// layouts (StageLayout.cs) or freely, by dragging. A set of them is an arrangement, which can be
// saved under a name as a scene. The Mac app's StageScene.swift, with the same rules.

/// <summary>What kind of picture an item on the Stage shows.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StageSourceKind>))]
public enum StageSourceKind
{
    Phone,
    Window,
    Camera,
}

/// <summary>One picture on the Stage: which source it shows, and where it goes in a free arrangement.</summary>
/// <param name="Id">Tells one item from another, whatever it shows.</param>
/// <param name="Kind">Phone, window or camera.</param>
/// <param name="Key">Which source: a phone's slot number ("2"), a window's name as Mirror Wall calls it
/// ("Docs – Edge"), or a camera's device ID.</param>
/// <param name="Label">A name to show while the source isn't there: "Slot 2", "Docs – Edge", "Logitech Brio".</param>
/// <param name="Frame">Where it goes in a free arrangement, as fractions of the Stage's width and height
/// (y pointing down). The picture fits inside this box, centered. Null until it has been placed.</param>
/// <param name="Turns">Quarter turns clockwise the picture is turned on the Stage (0 to 3), e.g. for a
/// camera mounted on its side. Null for none.</param>
/// <param name="Hidden">Kept in the scene but not shown for now (its chip in the control bar is off).
/// Null for shown.</param>
/// <param name="Name">A name the person gave it (Rename… in its menu), used instead of
/// <paramref name="Label"/> where it's shown.</param>
public sealed record StageItem(Guid Id, StageSourceKind Kind, string Key, string Label, StageRect? Frame = null, int? Turns = null, bool? Hidden = null, string? Name = null)
{
    /// <summary>The most characters of a name a chip in the control bar shows before its "…".</summary>
    public const int ChipNameLimit = 28;

    /// <summary>What to call it: the name it was given, or else its label.</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Label : Name.Trim();

    /// <summary>Its name as the control bar's chip shows it: a long title is cut short (the full name is in
    /// the chip's tooltip), so one window can't stretch the bar.</summary>
    [JsonIgnore]
    public string ChipName
    {
        get
        {
            string text = DisplayName.Trim();
            return text.Length > ChipNameLimit ? text[..(ChipNameLimit - 1)].TrimEnd() + "…" : text;
        }
    }

    public static StageItem Create(StageSourceKind kind, string key, string label, StageRect? frame = null) =>
        new(Guid.NewGuid(), kind, key, label, frame);

    /// <summary>Quarter turns clockwise, 0 to 3.</summary>
    [JsonIgnore]
    public int QuarterTurns => ((Turns ?? 0) % 4 + 4) % 4;

    [JsonIgnore]
    public bool IsHidden => Hidden ?? false;

    /// <summary>The shape (width over height) of a picture of this shape once the item's turns apply.</summary>
    public double TurnedAspect(double aspect) => QuarterTurns % 2 == 1 && aspect > 0 ? 1 / aspect : aspect;
}

/// <summary>What's behind the pictures on the Stage: a color, or a picture filling it.</summary>
/// <param name="Color">"#RRGGBB".</param>
/// <param name="Image">A copied picture's file name or a "builtin:" identifier; drawn filling
/// the Stage (cropped to its shape), over <paramref name="Color"/> if both are set.</param>
public sealed record StageBackground(string? Color = null, string? Image = null);

/// <summary>Bundled pictures shared by the Stage and its standby screen.</summary>
public static class StageBuiltInBackgrounds
{
    private const string Prefix = "builtin:";

    public static IReadOnlyList<(string Name, string Image)> Choices { get; } =
    [
        ("Deep Slate", "builtin:deep-slate"),
        ("Deep Pine", "builtin:deep-pine"),
        ("Warm Umber", "builtin:warm-umber"),
        ("Deep Cobalt", "builtin:deep-cobalt"),
        ("Deep Plum", "builtin:deep-plum"),
    ];

    public static string? Slug(string image)
    {
        foreach (var choice in Choices)
        {
            if (choice.Image == image) return choice.Image[Prefix.Length..];
        }
        return null;
    }

    public static bool IsBuiltIn(string? image) => image?.StartsWith(Prefix, StringComparison.Ordinal) == true;
}

/// <summary>The items on the Stage, and how they're placed.</summary>
public sealed record StageArrangement
{
    /// <summary>How items are placed for you, or null to place them freely, each where its
    /// <see cref="StageItem.Frame"/> says.</summary>
    public StageLayout? Automatic { get; init; } = StageLayout.SideBySide;

    /// <summary>In drawing order: later items are in front of earlier ones.</summary>
    public IReadOnlyList<StageItem> Items { get; init; } = [];

    /// <summary>What's behind the pictures in this scene; null for the Stage's usual background.</summary>
    public StageBackground? Background { get; init; }

    [JsonIgnore]
    public bool IsFree => Automatic == null;

    public bool Equals(StageArrangement? other) =>
        other != null && Automatic == other.Automatic && Background == other.Background && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Automatic, Background, Items.Count);
}

/// <summary>An arrangement saved under a name, to come back to.</summary>
/// <param name="Locked">Locked: the scene keeps its arrangement. Changes made while it shows (hiding a
/// picture, say) last until the scene is chosen again. Null for unlocked, where every change is kept.</param>
public sealed record SavedStageLayout(Guid Id, string Name, StageArrangement Arrangement, bool? Locked = null)
{
    [JsonIgnore]
    public bool IsLocked => Locked ?? false;
}

/// <summary>Colors written "#RRGGBB", for the Stage's backgrounds.</summary>
public static class StageColor
{
    /// <summary>Red, green and blue (0 to 1) from "#RRGGBB" or "RRGGBB"; null for anything else.</summary>
    public static (double Red, double Green, double Blue)? Components(string hex)
    {
        string text = hex.Trim();
        if (text.StartsWith('#')) text = text[1..];
        if (text.Length != 6 || !uint.TryParse(text, System.Globalization.NumberStyles.AllowHexSpecifier, null, out uint value)) return null;
        return (((value >> 16) & 0xFF) / 255.0, ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0);
    }

    /// <summary>"#RRGGBB" for red, green and blue from 0 to 1 (clamped).</summary>
    public static string Hex(double red, double green, double blue)
    {
        static int Byte(double value) => (int)Math.Round(Math.Min(Math.Max(value, 0), 1) * 255, MidpointRounding.AwayFromZero);
        return $"#{Byte(red):X2}{Byte(green):X2}{Byte(blue):X2}";
    }
}

public static partial class Stage
{
    /// <summary>
    /// The size of a window's or camera's picture on the Stage in an automatic layout, in the same
    /// units as <see cref="PhoneSize"/> (an iPhone 17 Pro Max's longer side is 1): a landscape picture is
    /// 1.2 wide, so a window beside a phone is a little shorter than the phone, and a portrait one is
    /// 1 tall.
    /// </summary>
    public static (double Width, double Height) SourceSize(double aspect)
    {
        if (aspect <= 0) return (1.2, 1.2 * 9 / 16);
        return aspect >= 1 ? (1.2, 1.2 / aspect) : (aspect, 1);
    }

    /// <summary>A starting box for an item put into a free arrangement; each new one sits a little lower
    /// and further right than the one before, so they don't hide each other.</summary>
    public static StageRect DefaultFrame(int index)
    {
        double step = Math.Max(0, index) % 6 * 0.03;
        return new StageRect(0.2 + step, 0.12 + step, 0.3, 0.6);
    }

    /// <summary>The biggest rectangle of this shape (width over height) that fits in <paramref name="box"/>,
    /// centered in it. With no sensible shape, or an empty box, the box itself.</summary>
    public static StageRect Fit(double aspect, StageRect box)
    {
        if (aspect <= 0 || box.Width <= 0 || box.Height <= 0) return box;
        if (aspect > box.Width / box.Height)
        {
            double height = box.Width / aspect;
            return new StageRect(box.X, box.Y + (box.Height - height) / 2, box.Width, height);
        }
        double width = box.Height * aspect;
        return new StageRect(box.X + (box.Width - width) / 2, box.Y, width, box.Height);
    }

    /// <summary>How far to shift a rectangle being dragged so that its left, middle or right lines up
    /// with one of <paramref name="xTargets"/>, and its top, middle or bottom with one of
    /// <paramref name="yTargets"/>, when one is within <paramref name="threshold"/>; zero on an axis where
    /// nothing is close enough.</summary>
    public static (double Dx, double Dy) SnapOffset(StageRect rect, IEnumerable<double> xTargets, IEnumerable<double> yTargets, double threshold)
    {
        static double Nearest(double[] edges, IEnumerable<double> targets, double threshold)
        {
            double? best = null;
            foreach (double edge in edges)
            {
                foreach (double target in targets)
                {
                    double delta = target - edge;
                    if (Math.Abs(delta) <= threshold && (best == null || Math.Abs(delta) < Math.Abs(best.Value))) best = delta;
                }
            }
            return best ?? 0;
        }
        return (Nearest([rect.X, rect.MidX, rect.MaxX], xTargets, threshold), Nearest([rect.Y, rect.MidY, rect.MaxY], yTargets, threshold));
    }
}

/// <summary>Names for windows that Mirror Wall puts on the Stage or sends to OBS, as OBS lists them.</summary>
public static class WindowFeedName
{
    /// <summary>The longest name made from a window's title, so a browser tab's page title doesn't make
    /// an unreadable entry in OBS's list.</summary>
    public const int LongestTitle = 60;

    /// <summary>"Edge – Docs" from the app's name and the window's title; just the app's name when the
    /// window has no title, or the title is the app's name; "Window" when Windows gave neither.</summary>
    public static string Make(string? app, string? title)
    {
        app = Clean(app);
        title = Clean(title);
        if (title is { Length: > LongestTitle })
        {
            title = title[..LongestTitle].TrimEnd(' ', '\t') + "…";
        }
        if (app != null && title != null && title != app) return $"{app} – {title}";
        return app ?? title ?? "Window";
    }

    /// <summary><paramref name="name"/>, or "name 2", "name 3"… when it's already taken, so two windows
    /// from the same app stay apart in OBS's list.</summary>
    public static string Unique(string name, IEnumerable<string> taken)
    {
        var used = taken as ICollection<string> ?? taken.ToList();
        if (!used.Contains(name)) return name;
        int number = 2;
        while (used.Contains($"{name} {number}")) number++;
        return $"{name} {number}";
    }

    /// <summary>Reuses a saved scene's key for the same window before looking for a free key. A key
    /// on the Stage belongs to its own item, and a saved key for a different window stays reserved.</summary>
    public static string Choose(string name, IReadOnlySet<string> here, IReadOnlySet<string> elsewhere, Func<string, bool> holds)
    {
        string prefix = name + " ";
        int FamilyNumber(string key)
        {
            if (key == name) return 1;
            if (key.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(key.AsSpan(prefix.Length), out int number) && number >= 2 && key == $"{prefix}{number}")
                return number;
            return 0;
        }

        var family = elsewhere.Where(key => !here.Contains(key))
            .Select(key => (Key: key, Number: FamilyNumber(key)))
            .Where(entry => entry.Number > 0)
            .OrderBy(entry => entry.Number);
        foreach (var entry in family)
        {
            if (holds(entry.Key)) return entry.Key;
        }

        // Every reserved key in this family has already been checked for reuse.
        for (int number = 1; ; number++)
        {
            string key = number == 1 ? name : $"{prefix}{number}";
            if (!here.Contains(key) && !elsewhere.Contains(key)) return key;
        }
    }

    private static string? Clean(string? text)
    {
        string? trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
