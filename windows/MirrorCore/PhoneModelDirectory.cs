using System.Text.Json;
using System.Text.Json.Serialization;

namespace MirrorWall.Core;

/// <summary>What looking up a model's name came to.</summary>
public abstract record PhoneModelLookup
{
    /// <summary>The name: already saved, or just looked up.</summary>
    public sealed record Found(string Name) : PhoneModelLookup;
    /// <summary>The lookup service has no page for this model (yet).</summary>
    public sealed record NotFound : PhoneModelLookup;
    /// <summary>Nothing was asked: lookups are switched off, the code isn't an Apple model code, or
    /// the service didn't know it within the last day.</summary>
    public sealed record Skipped : PhoneModelLookup;
    /// <summary>The service couldn't be reached, or answered with something that couldn't be used.</summary>
    public sealed record Failed(string Reason) : PhoneModelLookup;
}

/// <summary>
/// Names for model codes that <see cref="PhoneModels"/>' built-in table doesn't have: iPhones (and
/// iPads) newer than this copy of Mirror Wall. The first time one connects, its name is asked of
/// AppleDB (https://appledb.dev, a community-kept list of Apple devices) with just the model code,
/// and remembered in a file, so a new phone gets its name without a new Mirror Wall. Nothing is
/// asked for a model the built-in table has, and a failed lookup changes nothing: the phone is
/// shown with its model code, as before.
/// </summary>
public sealed class PhoneModelDirectory
{
    /// <summary>Fetches a page: its body and its HTTP status. Tests give it something that doesn't use the network.</summary>
    public delegate Task<(byte[] Data, int Status)> Fetch(Uri url);

    /// <summary>How long a model AppleDB didn't know is left alone before asking again.</summary>
    public static readonly TimeSpan RetryAfterMiss = TimeSpan.FromDays(1);

    /// <summary>The directory the app uses. Until <see cref="Configure"/> it has no file and no lookups.</summary>
    public static PhoneModelDirectory Shared { get; } = new(isEnabled: () => false);

    /// <summary>What's saved in the file.</summary>
    internal sealed class Saved
    {
        /// <summary>Model code → name, for every model looked up so far.</summary>
        [JsonPropertyName("names")] public Dictionary<string, string> Names { get; set; } = new();
        /// <summary>Model code → when (seconds since 1970) AppleDB last said it had no such device.</summary>
        [JsonPropertyName("misses")] public Dictionary<string, double> Misses { get; set; } = new();
    }

    private readonly object gate = new();
    private readonly Fetch fetch;
    private string? file;
    private Func<bool> isEnabled;
    private Dictionary<string, string> names = new();
    private Dictionary<string, double> misses = new();
    /// <summary>Lookups under way, so two slots meeting the same new model ask once.</summary>
    private readonly Dictionary<string, Task<PhoneModelLookup>> running = new();

    /// <summary>Raised (on a background thread) when a name has been looked up.</summary>
    public event Action? Learned;

    public PhoneModelDirectory(string? file = null, Func<bool>? isEnabled = null, Fetch? fetch = null)
    {
        this.fetch = fetch ?? FetchOverNetwork;
        this.isEnabled = isEnabled ?? (() => true);
        if (file != null) Configure(file, this.isEnabled);
    }

    /// <summary>Saves to this file from now on, reading what an earlier launch saved, and looks names
    /// up while <paramref name="isEnabled"/> says so.</summary>
    public void Configure(string path, Func<bool> isEnabled)
    {
        Saved? saved = null;
        try
        {
            if (File.Exists(path)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged file starts over.
        }
        lock (gate)
        {
            file = path;
            this.isEnabled = isEnabled;
            // The file is plain text anyone can edit, so only entries that could have come from here count.
            names = (saved?.Names ?? new()).Where(entry => IsModelCode(entry.Key) && IsUsable(entry.Value))
                .ToDictionary(entry => entry.Key, entry => entry.Value);
            misses = saved?.Misses ?? new();
        }
    }

    /// <summary>The name looked up for this code earlier, if any. Never asks the network.</summary>
    public string? NameFor(string code)
    {
        lock (gate) return names.TryGetValue(code, out var name) ? name : null;
    }

    /// <summary>Asks for this model's name if it isn't known, and saves the answer. Safe to call for
    /// every connection: a known model, a model asked about in the last day, a switched-off lookup
    /// and a code that isn't Apple's all return without asking.</summary>
    public Task<PhoneModelLookup> LookUpAsync(string code, DateTimeOffset? now = null)
    {
        var time = now ?? DateTimeOffset.UtcNow;
        lock (gate)
        {
            if (names.TryGetValue(code, out var name)) return Task.FromResult<PhoneModelLookup>(new PhoneModelLookup.Found(name));
            if (running.TryGetValue(code, out var underway)) return underway;
            if (!IsModelCode(code) || !isEnabled()) return Task.FromResult<PhoneModelLookup>(new PhoneModelLookup.Skipped());
            if (misses.TryGetValue(code, out var missedAt) && time.ToUnixTimeSeconds() - missedAt < RetryAfterMiss.TotalSeconds)
                return Task.FromResult<PhoneModelLookup>(new PhoneModelLookup.Skipped());
            var started = Task.Run(() => FetchNameAsync(code, time));
            running[code] = started;
            return started;
        }
    }

    private async Task<PhoneModelLookup> FetchNameAsync(string code, DateTimeOffset now)
    {
        if (LookupUrl(code) is not Uri url)
        {
            Finish(code, null, miss: false, now);
            return new PhoneModelLookup.Skipped();
        }
        PhoneModelLookup result;
        bool miss = false;
        try
        {
            var (data, status) = await fetch(url).ConfigureAwait(false);
            if (status == 200 && NameFromAppleDb(data, code) is string name)
            {
                Finish(code, name, miss: false, now);
                return new PhoneModelLookup.Found(name);
            }
            if (status == 404)
            {
                miss = true;
                result = new PhoneModelLookup.NotFound();
            }
            else if (status == 200)
            {
                miss = true;
                result = new PhoneModelLookup.Failed("the answer wasn't a device page Mirror Wall could read");
            }
            else
            {
                result = new PhoneModelLookup.Failed($"the lookup service answered {status}");
            }
        }
        catch (Exception error)
        {
            // No connection, say: not the service's last word, so the next connection asks again. Nothing
            // here may leave the lookup unfinished, or the model would never be asked about again.
            result = new PhoneModelLookup.Failed(error.Message);
        }
        Finish(code, null, miss, now);
        return result;
    }

    private void Finish(string code, string? name, bool miss, DateTimeOffset now)
    {
        lock (gate)
        {
            running.Remove(code);
            if (name != null)
            {
                names[code] = name;
                misses.Remove(code);
            }
            else if (miss)
            {
                misses[code] = now.ToUnixTimeSeconds();
            }
            if ((name != null || miss) && file != null)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    string temporary = file + ".new";
                    File.WriteAllText(temporary, JsonSerializer.Serialize(new Saved { Names = names, Misses = misses }));
                    File.Move(temporary, file, overwrite: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // The answer still counts for this launch; it's just asked for again next time.
                }
            }
        }
        if (name != null) Learned?.Invoke();
    }

    // MARK: Codes, addresses and answers

    /// <summary>"iPhone18,5", "iPad14,3": an Apple model code. Anything else is never sent anywhere,
    /// since a phone on the network picks its own model string.</summary>
    public static bool IsModelCode(string? code)
    {
        if (code == null || Family(code) is not string family) return false;
        string[] numbers = code[family.Length..].Split(',');
        return numbers.Length == 2 && numbers.All(part => part.Length is >= 1 and <= 3 && part.All(c => c is >= '0' and <= '9'));
    }

    private static string? Family(string code) =>
        new[] { "iPhone", "iPad", "iPod" }.FirstOrDefault(family => code.StartsWith(family, StringComparison.Ordinal));

    /// <summary>AppleDB's page for one device: https://api.appledb.dev/device/iPhone18,5.json</summary>
    public static Uri? LookupUrl(string code) =>
        IsModelCode(code) ? new Uri($"https://api.appledb.dev/device/{code}.json") : null;

    /// <summary>The device's name from AppleDB's page for it, e.g.
    /// <c>{"name":"iPhone 17e","identifier":["iPhone18,5"],…}</c> → "iPhone 17e". Null unless the page
    /// is for this very model and the name looks like a phone's.</summary>
    public static string? NameFromAppleDb(byte[] data, string code)
    {
        if (data.Length > 100_000 || Family(code) is not string family) return null;
        try
        {
            using var page = JsonDocument.Parse(data);
            var device = page.RootElement;
            if (device.ValueKind != JsonValueKind.Object
                || !device.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String) return null;
            bool forThisModel = false;
            if (device.TryGetProperty("identifier", out var identifier))
            {
                if (identifier.ValueKind == JsonValueKind.String) forThisModel = identifier.GetString() == code;
                else if (identifier.ValueKind == JsonValueKind.Array)
                    forThisModel = identifier.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == code);
            }
            string cleaned = (nameElement.GetString() ?? "").Trim();
            return forThisModel && cleaned.StartsWith(family, StringComparison.Ordinal) && IsUsable(cleaned) ? cleaned : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsUsable(string name) => name.Length is > 0 and <= 60 && !name.Any(char.IsControl);

    private static readonly HttpClient Client = MakeClient();

    private static HttpClient MakeClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MirrorWall");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    /// <summary>The real lookup: a plain GET, giving up after 15 seconds.</summary>
    private static async Task<(byte[] Data, int Status)> FetchOverNetwork(Uri url)
    {
        using var response = await Client.GetAsync(url).ConfigureAwait(false);
        return (await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false), (int)response.StatusCode);
    }
}
