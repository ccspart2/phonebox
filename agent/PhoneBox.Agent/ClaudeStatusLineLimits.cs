using System.Collections.Concurrent;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// The 5-hour and weekly usage Claude Code itself last gave its status line, from the newest
/// &lt;config folder&gt;/phonebox/context/&lt;sessionId&gt;.json (tools/claude-context-statusline.sh saves the whole status line
/// JSON there after every reply). Claude Code sends rate_limits.five_hour / seven_day (used_percentage, resets_at in
/// Unix seconds) to the status line of a claude.ai Pro or Max sign-in.
///
/// The usage endpoint the quota card reads is rate limited (one 429 can hold a card for up to an hour), while this
/// file is rewritten after every reply, so a newer status line reading replaces the card's two windows. The card
/// still falls back to the endpoint when Claude Code has not run for a while, or on a plan without these windows.
/// </summary>
internal static class ClaudeStatusLineLimits
{
    internal sealed record Reading(double? FiveHour, long? FiveHourResetsAt, double? Weekly, long? WeeklyResetsAt, long WrittenMs);

    private sealed record CacheEntry(long CheckedMs, Reading? Reading);
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new();

    /// <summary>How long a folder's reading is reused before the folder is looked at again.</summary>
    internal const long CheckEveryMs = 5_000;
    // a status line reply is a couple of kilobytes; anything far bigger is not one
    private const int MaxFileBytes = 256 * 1024;
    // only the newest few chats are tried: an older one cannot be newer than the endpoint's reading anyway
    private const int NewestFiles = 5;

    /// <summary>The newest status line reading with usage windows in <paramref name="claudeDir"/>, or null.</summary>
    internal static Reading? Read(string claudeDir, long nowMs)
    {
        var dir = Path.Combine(claudeDir, "phonebox", "context");
        if (Cache.TryGetValue(dir, out var hit) && nowMs - hit.CheckedMs is >= 0 and < CheckEveryMs) return hit.Reading;
        Reading? found = null;
        try
        {
            if (Directory.Exists(dir))
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(NewestFiles))
                {
                    if (f.Length > MaxFileBytes) continue;
                    byte[] bytes;
                    try { bytes = File.ReadAllBytes(f.FullName); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // replaced mid-read
                    if (Parse(bytes, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds()) is { } r) { found = r; break; }
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Cache[dir] = new CacheEntry(nowMs, found);
        return found;
    }

    /// <summary>The rate_limits part of one status line JSON; null without either window.</summary>
    internal static Reading? Parse(byte[] json, long writtenMs)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("rate_limits", out var rl) || rl.ValueKind != JsonValueKind.Object) return null;
            var (five, fiveAt) = Window(rl, "five_hour");
            var (week, weekAt) = Window(rl, "seven_day");
            return five is null && week is null ? null : new Reading(five, fiveAt, week, weekAt, writtenMs);
        }
        catch (JsonException) { return null; }
    }

    private static (double? Percent, long? ResetsAtMs) Window(JsonElement rl, string key)
    {
        if (!rl.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) return (null, null);
        double? pct = w.TryGetProperty("used_percentage", out var p) && p.ValueKind == JsonValueKind.Number
            && p.TryGetDouble(out var d) && double.IsFinite(d) ? Math.Clamp(d, 0, 100) : null;
        long? at = w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetInt64(out var s) && s > 0
            ? (s < 100_000_000_000 ? s * 1000 : s) : null; // seconds, but take milliseconds too
        return (pct, at);
    }

    /// <summary>
    /// <paramref name="card"/> with its 5-hour and weekly windows taken from <paramref name="reading"/> when that is
    /// newer than the card's own reading. The card's error (an expired token, a 429) no longer applies then: the figures
    /// are current.
    /// </summary>
    internal static QuotaProvider Apply(QuotaProvider card, Reading? reading)
    {
        if (reading is null || card.UpdatedAt is { } updated && updated >= reading.WrittenMs) return card;
        var limits = card.Limits.ToList();
        Put(limits, "5-hour session", 18_000, reading.FiveHour, reading.FiveHourResetsAt, at: 0);
        Put(limits, "Weekly", 604_800, reading.Weekly, reading.WeeklyResetsAt,
            at: limits.FindIndex(l => l.Label == "5-hour session") + 1);
        return card with { Limits = limits, UpdatedAt = reading.WrittenMs, Error = null };
    }

    private static void Put(List<QuotaLimit> limits, string label, long windowSec, double? percent, long? resetsAt, int at)
    {
        if (percent is not { } pct) return;
        var severity = pct >= 100 ? "critical" : pct >= 80 ? "warning" : "normal";
        var i = limits.FindIndex(l => l.Label == label);
        if (i >= 0)
            limits[i] = limits[i] with
            {
                Percent = pct, ResetsAt = resetsAt ?? limits[i].ResetsAt, Severity = severity,
                DeltaPercent = null, ExpectedPercent = null, PaceOnTrack = null,
            };
        else limits.Insert(Math.Clamp(at, 0, limits.Count), new QuotaLimit(label, pct, resetsAt, windowSec, severity));
    }
}
