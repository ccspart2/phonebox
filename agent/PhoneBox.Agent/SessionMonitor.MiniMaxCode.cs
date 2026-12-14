using System.Text;
using System.Text.Json;

namespace PhoneBox.Agent;

public sealed partial class SessionMonitor
{
    private const int MiniMaxCodeMaxSessions = 50;
    private const int MiniMaxCodeMaxTitle = 120;
    private static readonly TimeSpan MiniMaxCodeWindow = TimeSpan.FromHours(3);
    private static readonly TimeSpan MiniMaxCodeBusyWindow = TimeSpan.FromMinutes(3);
    // The tail of the message log is enough for the last timestamp; the file is read in pieces, never whole.
    private const int MiniMaxCodeTailBytes = 32 * 1024;
    // A record longer than this is not read whole: the tail of it is a piece, not a record.
    private const long MiniMaxCodeMaxRecordBytes = 1024 * 1024;

    /// <summary>
    /// Recent MiniMax Code sessions, from <paramref name="sessionsRoot"/> (or ~/.minimax/v2/sessions). Every session
    /// has a folder there, named after the day it was started, with the session's manifest, its model and its
    /// messages. The manifest and the model file are parsed; of the message log only the tail is read, for the last
    /// timestamp (a short log is read whole, but only the timestamp of a record is looked at). The title MiniMax Code
    /// wrote for the session is kept only while the titles are shared. Prompts, replies and tool arguments are never
    /// kept or sent, and the first question of a session is never used for the row.
    /// </summary>
    internal IEnumerable<AgentSession> ReadMiniMaxCode(string? sessionsRoot = null, bool titles = false)
    {
        var root = sessionsRoot ?? Path.Combine(Home, ".minimax", "v2", "sessions");
        if (!Directory.Exists(root)) yield break;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var cutoff = now - (long)MiniMaxCodeWindow.TotalMilliseconds;
        var cutoffTime = DateTimeOffset.FromUnixTimeMilliseconds(cutoff).UtcDateTime;

        var shown = new List<(string Dir, long Since)>();
        foreach (var dir in MiniMaxCodeSessionDirs(root))
        {
            try
            {
                var since = MiniMaxCodeSince(dir, cutoffTime);
                if (since is null || since.Value < cutoff) continue;
                shown.Add((dir, since.Value));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }

        foreach (var (dir, since) in shown.OrderByDescending(x => x.Since).Take(MiniMaxCodeMaxSessions))
        {
            AgentSession? session = null;
            try
            {
                session = MiniMaxCodeSession(dir, since, titles, now);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                log.LogDebug("minimax code sessions: {Msg}", ex.Message);
            }
            if (session is not null) yield return session;
        }
    }

    /// <summary>
    /// The session folders under the dated folders (year/month/day). A day is not skipped: a session that started on
    /// an earlier day can still be running, and it is the times of its own files that say so. The name of the day
    /// says nothing (and a day that is not a date at all is not a reason to read nothing).
    /// </summary>
    private static IEnumerable<string> MiniMaxCodeSessionDirs(string root)
    {
        foreach (var year in MiniMaxCodeDirs(root))
        foreach (var month in MiniMaxCodeDirs(year))
        foreach (var day in MiniMaxCodeDirs(month))
        foreach (var session in MiniMaxCodeDirs(day))
        {
            bool hasManifest;
            try { hasManifest = File.Exists(Path.Combine(session, "manifest.json")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (hasManifest) yield return session;
        }
    }

    /// <summary>The folders in a folder: one that cannot be read is skipped, not the whole list.</summary>
    private static string[] MiniMaxCodeDirs(string path)
    {
        try { return Directory.GetDirectories(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>When the session last said something: the last message's own timestamp, else the manifest's.</summary>
    private static long? MiniMaxCodeSince(string dir, DateTime cutoffTime)
    {
        var messages = Path.Combine(dir, "messages.jsonl");
        if (File.Exists(messages) && MiniMaxCodeFresh(messages, cutoffTime) && MiniMaxCodeLastStamp(messages) is { } stamp)
            return stamp;
        var manifest = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifest) || !MiniMaxCodeFresh(manifest, cutoffTime)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
        return MiniMaxCodeNum(doc.RootElement, "updatedAtMs") ?? MiniMaxCodeNum(doc.RootElement, "createdAtMs");
    }

    /// <summary>Whether the file itself is newer than the window: an older one is not read at all.</summary>
    private static bool MiniMaxCodeFresh(string path, DateTime cutoffTime)
    {
        try { return new FileInfo(path).LastWriteTimeUtc > cutoffTime; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private AgentSession? MiniMaxCodeSession(string dir, long since, bool titles, long now)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")));
        var root = doc.RootElement;
        var id = MiniMaxCodeStr(root, "sessionId") ?? Path.GetFileName(dir);
        var created = MiniMaxCodeNum(root, "createdAtMs") ?? since;
        var model = MiniMaxCodeModel(dir);

        var title = titles ? MiniMaxCodeTitle(root) : null;
        var busy = now - since < (long)MiniMaxCodeBusyWindow.TotalMilliseconds;
        var name = MiniMaxCodeName(model, id);

        return new AgentSession(
            Id: "minimax-code:" + id,
            Tool: "minimax-code",
            Name: name,
            Project: "",
            Status: busy ? "busy" : "idle",
            WaitingFor: null,
            Since: since,
            StartedAt: created,
            Model: model,
            Title: title,
            UntitledName: name);
    }

    /// <summary>The model the session runs on, from the call it was made with.</summary>
    private static string? MiniMaxCodeModel(string dir)
    {
        var path = Path.Combine(dir, "llm-call.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var model = MiniMaxCodeStr(doc.RootElement, "model");
            return string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        }
        // a model file that cannot be read leaves the session without a model, not without its row
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The row's name without a shared title: the model and a short session id.</summary>
    private static string MiniMaxCodeName(string? model, string id)
    {
        var shortId = id.Length > 6 ? id[..6] : id;
        return string.IsNullOrWhiteSpace(model) ? shortId : model + "-" + shortId;
    }

    /// <summary>
    /// The title of the session: the one MiniMax Code wrote for it, in its manifest. Nothing else is used for the
    /// row: the first question of the session is never read, so no prompt text can reach the phone, and a session
    /// without a title of its own keeps its short name.
    /// </summary>
    private static string? MiniMaxCodeTitle(JsonElement manifest)
    {
        var title = MiniMaxCodeStr(manifest, "title") ?? MiniMaxCodeStr(manifest, "name");
        if (string.IsNullOrWhiteSpace(title)) return null;
        var trimmed = title.Trim();
        return trimmed.Length > MiniMaxCodeMaxTitle ? trimmed[..MiniMaxCodeMaxTitle].TrimEnd() + "\u2026" : trimmed;
    }

    /// <summary>
    /// The timestamp of the last complete record of the message log. The tail is looked at first: a record that does not
    /// parse (one being written, or a piece of one) is passed over for the one before it. Only when the tail holds no
    /// whole record is the record it starts in read from its own start, and only if it is no longer than the cap: the
    /// search for its start stops at the cap too, so a huge record is not read back every pass.
    /// </summary>
    private static long? MiniMaxCodeLastStamp(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = fs.Length;
            var take = (int)Math.Min(length, MiniMaxCodeTailBytes);
            var start = length - take;
            var lines = MiniMaxCodeRead(fs, start, take).Split('\n');
            // the first line of a tail that starts mid-file is a piece of a record, not a record
            for (var i = lines.Length - 1; i >= (start > 0 ? 1 : 0); i--)
                if (MiniMaxCodeStampOf(lines[i]) is { } stamp) return stamp;
            if (start == 0) return null;

            var from = MiniMaxCodeRecordStart(fs, start, MiniMaxCodeMaxRecordBytes);
            if (from is not { } at || length - at > MiniMaxCodeMaxRecordBytes) return null;
            // the tail had no whole record, so the record it starts in is the last one: read from its start
            var whole = MiniMaxCodeRead(fs, at, (int)(length - at)).Split('\n');
            for (var i = whole.Length - 1; i >= 0; i--)
                if (MiniMaxCodeStampOf(whole[i]) is { } stamp) return stamp;
            // the last record is still being written: the one before it is the last complete one, within what is left
            // of the cap
            var budget = MiniMaxCodeMaxRecordBytes - (length - at);
            if (at == 0 || budget <= 0) return null;
            var before = MiniMaxCodeRecordStart(fs, at - 1, budget);
            if (before is not { } from2) return null;
            return MiniMaxCodeStampOf(MiniMaxCodeRead(fs, from2, (int)(at - from2)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string MiniMaxCodeRead(FileStream fs, long start, int count)
    {
        fs.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[count];
        fs.ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }

    private static long? MiniMaxCodeStampOf(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length > 0 && trimmed.EndsWith('}') ? MiniMaxCodeTimestamp(trimmed) : null;
    }

    /// <summary>The timestamp of a message line, in milliseconds.</summary>
    private static long? MiniMaxCodeTimestamp(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var message = MiniMaxCodeProp(doc.RootElement, "message");
            return message is { } m ? MiniMaxCodeNum(m, "timestamp") : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Where the record that is cut at <paramref name="at"/> begins: the newline before it, looked for at most
    /// <paramref name="limit"/> bytes back (null beyond that).
    /// </summary>
    private static long? MiniMaxCodeRecordStart(FileStream fs, long at, long limit)
    {
        const int chunk = 4096;
        var pos = at;
        var buffer = new byte[chunk];
        while (pos > 0)
        {
            if (at - pos >= limit) return null;
            var read = (int)Math.Min(chunk, pos);
            pos -= read;
            fs.Seek(pos, SeekOrigin.Begin);
            fs.ReadExactly(buffer.AsSpan(0, read));
            for (var i = read - 1; i >= 0; i--)
                if (buffer[i] == (byte)'\n') return pos + i + 1;
        }
        return 0; // the whole file is one record
    }

    private static JsonElement? MiniMaxCodeProp(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : null;

    private static string? MiniMaxCodeStr(JsonElement e, string name) =>
        MiniMaxCodeProp(e, name) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    private static long? MiniMaxCodeNum(JsonElement e, string name) =>
        MiniMaxCodeProp(e, name) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt64(out var v) ? v : null;
}
