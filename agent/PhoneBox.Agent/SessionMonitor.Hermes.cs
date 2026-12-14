using Microsoft.Data.Sqlite;

namespace PhoneBox.Agent;

public sealed partial class SessionMonitor
{
    private const int HermesMaxSessions = 50;
    private static readonly TimeSpan HermesWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan HermesBusyWindow = TimeSpan.FromMinutes(3);

    // The sources Hermes' own session picker leaves out: scheduled, delegated and machine-written chats are not the
    // sessions someone keeps on a desk panel. User surfaces (cli, gui, desktop, messaging) stay.
    private const string HermesHiddenSources = "'cron','kanban','subagent','webhook','push','tool','one-shot','oneshot'";

    /// <summary>The Hermes home: $HERMES_HOME, else %LOCALAPPDATA%\hermes on Windows, else ~/.hermes.</summary>
    internal static string HermesHome()
    {
        var env = Environment.GetEnvironmentVariable("HERMES_HOME");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env.Trim());
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local))
            {
                var dir = Path.Combine(local, "hermes");
                if (Directory.Exists(dir)) return dir;
            }
        }
        return Path.Combine(Home, ".hermes");
    }

    /// <summary>The stores under <paramref name="home"/>: its own state.db and one per named profile.</summary>
    internal static IEnumerable<string> HermesDatabases(string? home = null)
    {
        var root = home ?? HermesHome();
        var main = Path.Combine(root, "state.db");
        if (File.Exists(main)) yield return main;
        var profiles = Path.Combine(root, "profiles");
        if (!Directory.Exists(profiles)) yield break;
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(profiles).ToList(); }
        catch (Exception) { yield break; }
        foreach (var dir in dirs)
        {
            var db = Path.Combine(dir, "state.db");
            if (File.Exists(db)) yield return db;
        }
    }

    /// <summary>
    /// A read-only handle on a Hermes SQLite store, shared by the sessions and the office readers. The store belongs to
    /// Hermes: this handle must never write, migrate or checkpoint it.
    /// </summary>
    internal static SqliteConnection OpenHermesStore(string db, int timeoutSeconds = 5)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = db,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = timeoutSeconds,
        }.ToString());
        connection.Open();
        using var readOnly = connection.CreateCommand();
        readOnly.CommandText = "PRAGMA query_only = 1;";
        readOnly.ExecuteNonQuery();
        return connection;
    }

    /// <summary>
    /// Recent Hermes Agent sessions, read read-only from its SQLite store. Only the session row and its token counters
    /// leave the database: message text, system prompts and tool payloads are never selected, and the title is only
    /// selected while Settings › General › "Show Hermes session titles" is on. Hermes keeps the store at
    /// $HERMES_HOME/state.db (%LOCALAPPDATA%\hermes on Windows) and one per named profile.
    /// </summary>
    internal IEnumerable<AgentSession> ReadHermes(string? home = null, long? nowMs = null, bool titles = false)
    {
        var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var cutoffSeconds = (now - (long)HermesWindow.TotalMilliseconds) / 1000d;
        var rows = new Dictionary<string, AgentSession>(StringComparer.Ordinal);
        foreach (var db in HermesDatabases(home))
        {
            try
            {
                foreach (var s in ReadHermesDatabase(db, cutoffSeconds, now, titles))
                    // a store copied between profiles can hold the same id twice: the newest read wins
                    if (!rows.TryGetValue(s.Id, out var seen) || s.Since > seen.Since) rows[s.Id] = s;
            }
            catch (Exception ex) { log.LogDebug("hermes sessions ({Db}): {Msg}", db, ex.Message); }
        }
        return rows.Values.OrderByDescending(s => s.Since).Take(HermesMaxSessions);
    }

    private IEnumerable<AgentSession> ReadHermesDatabase(string db, double cutoffSeconds, long now, bool titles)
    {
        using var connection = OpenHermesStore(db);

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT s.id, s.model, s.cwd, s.started_at, s.last_activity_at, s.message_count,
                   {(titles ? "s.title" : "NULL")},
                   s.input_tokens, s.output_tokens, s.cache_read_tokens, s.reasoning_tokens,
                   CASE WHEN EXISTS (
                       SELECT 1 FROM session_admissions a
                       WHERE a.target_session_id = s.id AND a.status IN ('queued', 'started')
                   ) THEN 1 ELSE 0 END AS running
            FROM sessions s
            WHERE s.hidden = 0 AND s.archived = 0 AND s.message_count > 0 AND s.parent_session_id IS NULL
              AND s.source NOT IN ({HermesHiddenSources})
              AND COALESCE(s.last_activity_at, s.started_at) >= @cutoff
            ORDER BY COALESCE(s.last_activity_at, s.started_at) DESC
            LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@cutoff", cutoffSeconds);
        command.Parameters.AddWithValue("@limit", HermesMaxSessions);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var startedAt = HermesMs(reader.GetDouble(3));
            var lastActivity = reader.IsDBNull(4) ? startedAt : HermesMs(reader.GetDouble(4));
            var since = lastActivity > 0 ? lastActivity : startedAt;
            var running = reader.GetInt64(11) != 0;
            var project = HermesProject(reader.IsDBNull(2) ? null : reader.GetString(2));

            yield return new AgentSession(
                Id: "hermes:" + id,
                Tool: "hermes",
                Name: $"{project.ToLowerInvariant()}-{HermesShortId(id)}",
                Project: project,
                // Hermes writes an admission row when a turn starts; the store has no waiting-on-approval state
                Status: running ? "busy" : "idle",
                WaitingFor: null,
                Since: since,
                StartedAt: startedAt,
                Model: reader.IsDBNull(1) ? null : reader.GetString(1),
                TotalTokens: HermesLong(reader, 7) + HermesLong(reader, 8),
                InputTokens: HermesLong(reader, 7),
                OutputTokens: HermesLong(reader, 8),
                CachedInputTokens: HermesLong(reader, 9),
                ReasoningTokens: HermesLong(reader, 10),
                Title: titles && !reader.IsDBNull(6) ? CleanTitle(reader.GetString(6)) : null,
                Heartbeat: since,
                Recent: now - since < HermesBusyWindow.TotalMilliseconds);
        }
    }

    private static long HermesMs(double seconds) => seconds <= 0 ? 0 : (long)Math.Round(seconds * 1000d);

    private static long? HermesLong(SqliteDataReader r, int ordinal) => r.IsDBNull(ordinal) ? null : r.GetInt64(ordinal);

    private static string HermesProject(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return "hermes";
        var trimmed = cwd.Trim();
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(trimmed));
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static string HermesShortId(string id) => id.Length <= 6 ? id : id[^6..];
}
