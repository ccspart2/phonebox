using System.Diagnostics;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// The "Hermes office" the phone's office widget draws: one row per Hermes profile (the agent, its state and its token
/// and cost totals) and the kanban boards Hermes keeps under its home. Everything is read read-only from files Hermes
/// already wrote — the same stores the sessions reader opens, plus <c>kanban/boards/&lt;slug&gt;/kanban.db</c> — and only
/// while Settings › General › "Hermes office" is on. Session and task titles are selected only while their own switch is
/// on; message text, prompts, task bodies, comments and tool payloads are never selected.
/// </summary>
public static class HermesOffice
{
    /// <summary>A profile with a session active this recently is "busy", as in Hermes' own office view.</summary>
    private static readonly TimeSpan BusyWindow = TimeSpan.FromSeconds(90);
    /// <summary>Online but quiet longer than this reads as "offline": no live work, no recent activity.</summary>
    private static readonly TimeSpan IdleWindow = TimeSpan.FromHours(24);
    /// <summary>Default cap on tasks per board when the setting is unset.</summary>
    internal const int DefaultTaskLimit = 24;
    /// <summary>Reading nine SQLite stores on every frame would be waste; the office changes slowly.</summary>
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(10);

    private static readonly object Gate = new();
    private static (string Key, long At, HermesOfficeSnapshot Value)? _cache;

    /// <summary>The office for this frame, or null while the switch is off.</summary>
    public static HermesOfficeSnapshot? Build(HermesConfig config, string? home = null, long? nowMs = null)
    {
        if (!config.Office) return null;
        var root = home ?? SessionMonitor.HermesHome();
        var limit = config.TaskLimit <= 0 ? DefaultTaskLimit : Math.Clamp(config.TaskLimit, 1, 200);
        var key = root + "|" + (config.ShareTaskTitles ? "titles" : "counts") + "|" + limit;
        lock (Gate)
        {
            var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_cache is { } hit && hit.Key == key && now - hit.At < (long)CacheFor.TotalMilliseconds) return hit.Value;
            var value = Read(root, config.ShareTaskTitles, now, limit);
            _cache = (key, now, value);
            return value;
        }
    }

    /// <summary>Reads the office now, without the frame cache (tests and a switch just turned on).</summary>
    internal static HermesOfficeSnapshot Read(string home, bool titles, long nowMs, int taskLimit = 0)
    {
        var online = GatewayOnline(home);
        var agents = Agents(home, online, nowMs);
        return new HermesOfficeSnapshot(online, titles, agents, Boards(home, titles, taskLimit));
    }

    private static List<HermesOfficeAgent> Agents(string home, bool online, long nowMs)
    {
        var rows = new List<HermesOfficeAgent>();
        var profileDir = Path.Combine(home, "profiles");
        if (Directory.Exists(profileDir))
        {
            // Enumerating can fail on a directory it cannot list, which must not cost the other sources.
            string[] dirs;
            try { dirs = [.. Directory.EnumerateDirectories(profileDir)]; }
            catch (Exception) { dirs = []; }
            foreach (var dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                var db = Path.Combine(dir, "state.db");
                if (!File.Exists(db)) continue;
                rows.Add(Agent(name, db, online, nowMs));
            }
        }
        // The store's own sessions carry the profile in profile_name; a home that never made a profile directory still
        // has an agent. Only the top-level store is read here: it is the one place that names them.
        var main = Path.Combine(home, "state.db");
        if (File.Exists(main))
        {
            var others = ProfileNames(main);
            foreach (var name in others)
            {
                if (rows.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                rows.Add(Agent(name, main, online, nowMs, name));
            }
        }
        return [.. rows
            .OrderBy(r => r.Status == "busy" ? 0 : r.Status == "idle" ? 1 : 2)
            .ThenByDescending(r => r.LastActive ?? 0)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The distinct profile names in a store, ignoring the empty one.</summary>
    private static List<string> ProfileNames(string db)
    {
        var names = new List<string>();
        try
        {
            using var c = SessionMonitor.OpenHermesStore(db, 3);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT profile_name FROM sessions WHERE profile_name IS NOT NULL AND profile_name <> '';";
            using var r = cmd.ExecuteReader();
            while (r.Read()) names.Add(r.GetString(0));
        }
        catch (Exception) { /* a store from another version: no extra agents */ }
        return names;
    }

    /// <summary>
    /// One agent. The totals are the profile's own sessions (its state.db holds only its rows when it has a profile
    /// directory); the status is judged on the computer's clock, never the phone's.
    /// </summary>
    private static HermesOfficeAgent Agent(string name, string db, bool online, long nowMs, string? profile = null)
    {
        long tokens = 0;
        double cost = 0;
        int sessions = 0;
        long? lastActive = null;
        string? model = null;
        try
        {
            using var c = SessionMonitor.OpenHermesStore(db, 3);
            using (var sum = c.CreateCommand())
            {
                sum.CommandText = $"""
                    SELECT COUNT(*),
                           COALESCE(SUM(input_tokens), 0) + COALESCE(SUM(output_tokens), 0),
                           COALESCE(SUM(COALESCE(actual_cost_usd, estimated_cost_usd, 0)), 0),
                           MAX(COALESCE(last_activity_at, started_at, ended_at))
                    FROM sessions
                    WHERE hidden = 0 AND archived = 0{(profile is null ? "" : " AND profile_name = @profile")};
                    """;
                if (profile is not null) sum.Parameters.AddWithValue("@profile", profile);
                using var r = sum.ExecuteReader();
                if (r.Read())
                {
                    sessions = r.GetInt32(0);
                    tokens = r.GetInt64(1);
                    cost = r.GetDouble(2);
                    if (!r.IsDBNull(3))
                    {
                        var seconds = r.GetDouble(3);
                        if (seconds > 0) lastActive = (long)Math.Round(seconds * 1000d);
                    }
                }
            }
            using (var latest = c.CreateCommand())
            {
                latest.CommandText = $"""
                    SELECT model FROM sessions
                    WHERE hidden = 0 AND archived = 0 AND model IS NOT NULL{(profile is null ? "" : " AND profile_name = @profile")}
                    ORDER BY COALESCE(last_activity_at, started_at) DESC LIMIT 1;
                    """;
                if (profile is not null) latest.Parameters.AddWithValue("@profile", profile);
                if (latest.ExecuteScalar() is string m && m.Length > 0) model = m;
            }
        }
        catch (Exception) { /* a store that cannot be read still names an offline agent */ }

        var status = !online || lastActive is null ? "offline"
            : nowMs - lastActive <= (long)BusyWindow.TotalMilliseconds ? "busy"
            : nowMs - lastActive <= (long)IdleWindow.TotalMilliseconds ? "idle"
            : "offline";
        return new HermesOfficeAgent(name, status, tokens, Math.Round(cost, 4), sessions, lastActive, model);
    }

    /// <summary>
    /// The kanban boards under <c>kanban/boards</c>. A board is a directory with a board.json (its name and icon) and a
    /// kanban.db (its tasks). The database's status column is reported as it is: a board with its own states is not
    /// folded into another's.
    /// </summary>
    private static List<HermesOfficeBoard> Boards(string home, bool titles, int taskLimit = 0)
    {
        var boards = new List<HermesOfficeBoard>();
        var dir = Path.Combine(home, "kanban", "boards");
        if (!Directory.Exists(dir)) return boards;
        // Same as the profiles: an unlistable boards directory leaves the agents in place.
        string[] dirs;
        try { dirs = [.. Directory.EnumerateDirectories(dir)]; }
        catch (Exception) { return boards; }
        foreach (var board in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var db = Path.Combine(board, "kanban.db");
            if (!File.Exists(db)) continue;
            var slug = Path.GetFileName(board);
            var (name, icon, color) = BoardMeta(Path.Combine(board, "board.json"), slug);
            try
            {
                using var c = SessionMonitor.OpenHermesStore(db, 3);
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "SELECT status, COUNT(*) FROM tasks GROUP BY status;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        if (r.IsDBNull(0)) continue;
                        counts[r.GetString(0)] = r.GetInt32(1);
                    }
                }
                var tasks = new List<HermesOfficeTask>();
                using (var cmd = c.CreateCommand())
                {
                    // blocked first (what needs a person), then open work, then what was finished most recently
                    cmd.CommandText = $"""
                        SELECT id, status, {(titles ? "title" : "NULL")}, assignee, priority
                        FROM tasks
                        ORDER BY CASE status WHEN 'blocked' THEN 0 WHEN 'todo' THEN 1 WHEN 'ready' THEN 2
                                             WHEN 'doing' THEN 3 WHEN 'in_progress' THEN 3 WHEN 'running' THEN 3
                                             WHEN 'review' THEN 4
                                             ELSE 5 END,
                                 priority DESC, COALESCE(completed_at, started_at, created_at) DESC
                        LIMIT {Math.Clamp(taskLimit <= 0 ? DefaultTaskLimit : taskLimit, 1, 200)};
                        """;
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        tasks.Add(new HermesOfficeTask(
                            r.GetString(0),
                            r.IsDBNull(1) ? "todo" : r.GetString(1),
                            titles && !r.IsDBNull(2) ? Clean(r.GetString(2)) : null,
                            r.IsDBNull(3) ? null : r.GetString(3),
                            r.IsDBNull(4) ? 0 : r.GetInt32(4)));
                    }
                }
                boards.Add(new HermesOfficeBoard(slug, name, icon, color, counts, tasks));
            }
            catch (Exception) { /* one unreadable board must not hide the others */ }
        }
        return boards;
    }

    private static (string Name, string? Icon, string? Color) BoardMeta(string path, string fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var name = Str(root, "name") ?? fallback;
            return (name, Str(root, "icon"), Str(root, "color"));
        }
        catch (Exception) { return (fallback, null, null); }
    }

    /// <summary>Whether Hermes' gateway is running. A state file left behind by a crash names a dead process, and the
    /// agents then read offline instead of busy.</summary>
    private static bool GatewayOnline(string home)
    {
        try
        {
            var path = Path.Combine(home, "gateway_state.json");
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (Str(root, "gateway_state") != "running") return false;
            if (root.TryGetProperty("pid", out var pid) && pid.ValueKind == JsonValueKind.Number && pid.TryGetInt32(out var id) && id > 0)
            {
                try { using var p = Process.GetProcessById(id); return !p.HasExited; }
                catch (Exception) { return false; }
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    /// <summary>A task title is one line: Hermes writes plain text, and a stray newline would break the row.</summary>
    private static string Clean(string title)
    {
        var text = title.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 120 ? text : text[..120].TrimEnd() + "…";
    }
}

public sealed record HermesOfficeAgent(string Name, string Status, long Tokens, double Cost, int Sessions,
    long? LastActive, string? Model);

public sealed record HermesOfficeTask(string Id, string Status, string? Title, string? Assignee, int Priority);

public sealed record HermesOfficeBoard(string Slug, string Name, string? Icon, string? Color,
    IReadOnlyDictionary<string, int> Counts, IReadOnlyList<HermesOfficeTask> Tasks);

public sealed record HermesOfficeSnapshot(bool Online, bool Titles, IReadOnlyList<HermesOfficeAgent> Agents,
    IReadOnlyList<HermesOfficeBoard> Boards);
