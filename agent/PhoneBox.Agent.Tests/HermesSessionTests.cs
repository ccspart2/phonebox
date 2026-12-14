using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

public sealed class HermesSessionTests : IDisposable
{
    private const string SessionId = "local-9de712828961325ee8990c2698411e8fe071e1fbe3787a22f91bf1d8cef68ce1";
    private const double NowSeconds = 1_800_000_000;
    private const long NowMs = (long)NowSeconds * 1000;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pb-hermes-" + Guid.NewGuid());
    private readonly SessionMonitor _monitor = new(NullLogger<SessionMonitor>.Instance);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string MainDb => Path.Combine(_root, "state.db");

    [Fact]
    public void RecentHermesSessionReportsProjectModelTokensAndStatus()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, SessionId, startedAt: NowSeconds - 600, lastActivity: NowSeconds - 60);

        var session = Assert.Single(_monitor.ReadHermes(home: _root, nowMs: NowMs));
        Assert.Equal("hermes:" + SessionId, session.Id);
        Assert.Equal("hermes", session.Tool);
        Assert.Equal("phonebox-" + SessionId[^6..], session.Name);
        Assert.Equal("phonebox", session.Project);
        Assert.Equal("idle", session.Status);
        Assert.Null(session.WaitingFor);
        Assert.Equal("hermes-large", session.Model);
        Assert.Equal(1000, session.TotalTokens);
        Assert.Equal(700, session.InputTokens);
        Assert.Equal(300, session.OutputTokens);
        Assert.Equal(50, session.CachedInputTokens);
        Assert.Equal(10, session.ReasoningTokens);
        Assert.Null(session.Title);
        Assert.Equal((long)(NowSeconds - 60) * 1000, session.Since);
        Assert.Equal((long)(NowSeconds - 600) * 1000, session.StartedAt);
    }

    [Fact]
    public void QueuedOrStartedAdmissionIsBusy()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, "queued-session", startedAt: NowSeconds - 600);
        AddAdmission(MainDb, "queued-session", "queued");
        InsertSession(MainDb, "started-session", startedAt: NowSeconds - 600);
        AddAdmission(MainDb, "started-session", "started");
        InsertSession(MainDb, "finished-session", startedAt: NowSeconds - 600);
        AddAdmission(MainDb, "finished-session", "terminal");

        var sessions = _monitor.ReadHermes(home: _root, nowMs: NowMs).ToDictionary(s => s.Id);
        Assert.Equal("busy", sessions["hermes:queued-session"].Status);
        Assert.Equal("busy", sessions["hermes:started-session"].Status);
        Assert.Equal("idle", sessions["hermes:finished-session"].Status);
    }

    [Fact]
    public void TitleIsShownOnlyWhenTitlesEnabled()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, SessionId, title: "SECRET TITLE", startedAt: NowSeconds - 600);

        var without = Assert.Single(_monitor.ReadHermes(home: _root, nowMs: NowMs));
        Assert.Null(without.Title);
        Assert.DoesNotContain("SECRET TITLE", JsonSerializer.Serialize(without));

        var with = Assert.Single(_monitor.ReadHermes(home: _root, nowMs: NowMs, titles: true));
        Assert.Equal("SECRET TITLE", with.Title);
    }

    [Theory]
    [InlineData("cron")]
    [InlineData("kanban")]
    [InlineData("subagent")]
    [InlineData("webhook")]
    [InlineData("push")]
    [InlineData("tool")]
    [InlineData("one-shot")]
    [InlineData("oneshot")]
    public void MachineWrittenSourcesAreSkipped(string source)
    {
        CreateStore(MainDb);
        InsertSession(MainDb, SessionId, source: source, startedAt: NowSeconds - 600);

        Assert.Empty(_monitor.ReadHermes(home: _root, nowMs: NowMs));
    }

    [Fact]
    public void UserFacingSourcesAreKept()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, "cli", source: "cli", startedAt: NowSeconds - 600);
        InsertSession(MainDb, "gui", source: "gui", startedAt: NowSeconds - 600);
        InsertSession(MainDb, "desktop", source: "desktop", startedAt: NowSeconds - 600);
        InsertSession(MainDb, "local", source: "local", startedAt: NowSeconds - 600);

        var sessions = _monitor.ReadHermes(home: _root, nowMs: NowMs).ToList();
        Assert.Equal(4, sessions.Count);
    }

    [Fact]
    public void ArchivedHiddenEmptyAndChildSessionsAreSkipped()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, "archived", archived: 1, startedAt: NowSeconds - 600);
        InsertSession(MainDb, "hidden", hidden: 1, startedAt: NowSeconds - 600);
        InsertSession(MainDb, "empty", messageCount: 0, startedAt: NowSeconds - 600);
        InsertSession(MainDb, "child", parent: "parent", startedAt: NowSeconds - 600);
        InsertSession(MainDb, "kept", startedAt: NowSeconds - 600);

        var session = Assert.Single(_monitor.ReadHermes(home: _root, nowMs: NowMs));
        Assert.Equal("hermes:kept", session.Id);
    }

    [Fact]
    public void SessionsOlderThanTheWindowAreSkipped()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, "recent", startedAt: NowSeconds - 600);
        InsertSession(MainDb, "old", startedAt: NowSeconds - (25 * 60 * 60));

        var session = Assert.Single(_monitor.ReadHermes(home: _root, nowMs: NowMs));
        Assert.Equal("hermes:recent", session.Id);
    }

    [Fact]
    public void SessionsAreSortedNewestFirstAndCappedAtFifty()
    {
        CreateStore(MainDb);
        for (int i = 0; i < 60; i++)
            InsertSession(MainDb, $"session-{i:D3}", startedAt: NowSeconds - 600 - i);

        var sessions = _monitor.ReadHermes(home: _root, nowMs: NowMs).ToList();
        Assert.Equal(50, sessions.Count);
        Assert.Equal("hermes:session-000", sessions[0].Id);
        Assert.Equal("hermes:session-049", sessions[^1].Id);
    }

    [Fact]
    public void SessionWithoutProjectFallsBackToHermes()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, SessionId, cwd: null, startedAt: NowSeconds - 600);

        var session = Assert.Single(_monitor.ReadHermes(home: _root, nowMs: NowMs));
        Assert.Equal("hermes", session.Project);
        Assert.Equal("hermes-" + SessionId[^6..], session.Name);
    }

    [Fact]
    public void MissingStoreYieldsNothing()
    {
        Assert.Empty(_monitor.ReadHermes(home: _root, nowMs: NowMs));
    }

    [Fact]
    public void NamedProfileStoresAreReadToo()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, "main-session", startedAt: NowSeconds - 600);
        var profileDb = Path.Combine(_root, "profiles", "work", "state.db");
        CreateStore(profileDb);
        InsertSession(profileDb, "work-session", startedAt: NowSeconds - 300);

        var sessions = _monitor.ReadHermes(home: _root, nowMs: NowMs).ToList();
        Assert.Equal(2, sessions.Count);
        Assert.Equal("hermes:work-session", sessions[0].Id);
        Assert.Equal("hermes:main-session", sessions[1].Id);
    }

    /// <summary>A project folder named with spaces and letters outside ASCII keeps its name, as Vibe's and Pi's do,
    /// instead of every such session showing up as "hermes".</summary>
    [Fact]
    public void AProjectFolderWithSpacesAndAccentsKeepsItsName()
    {
        CreateStore(MainDb);
        InsertSession(MainDb, SessionId, cwd: "/home/me/Çalışma Alanı/Yeni Proje/", startedAt: NowSeconds - 600);

        var session = Assert.Single(_monitor.ReadHermes(home: _root, nowMs: NowMs));
        Assert.Equal("Yeni Proje", session.Project);
        Assert.Equal("yeni proje-" + SessionId[^6..], session.Name);
    }

    private static void CreateStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE sessions (
                id TEXT PRIMARY KEY, source TEXT, model TEXT, title TEXT, cwd TEXT,
                started_at REAL, last_activity_at REAL, message_count INTEGER,
                input_tokens INTEGER, output_tokens INTEGER, cache_read_tokens INTEGER,
                reasoning_tokens INTEGER, hidden INTEGER NOT NULL DEFAULT 0,
                archived INTEGER NOT NULL DEFAULT 0, parent_session_id TEXT);
            CREATE TABLE session_admissions (target_session_id TEXT, status TEXT);
            """;
        command.ExecuteNonQuery();
    }

    private static void InsertSession(string path, string id, string source = "cli", string? model = "hermes-large",
        string? title = null, string? cwd = "/work/phonebox", double startedAt = NowSeconds, double? lastActivity = null,
        long messageCount = 3, long input = 700, long output = 300, long cacheRead = 50, long reasoning = 10,
        long hidden = 0, long archived = 0, string? parent = null)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sessions (id, source, model, title, cwd, started_at, last_activity_at, message_count,
                input_tokens, output_tokens, cache_read_tokens, reasoning_tokens, hidden, archived, parent_session_id)
            VALUES (@id, @source, @model, @title, @cwd, @started, @last, @messages,
                @input, @output, @cache, @reasoning, @hidden, @archived, @parent);
            """;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@source", source);
        command.Parameters.AddWithValue("@model", (object?)model ?? DBNull.Value);
        command.Parameters.AddWithValue("@title", (object?)title ?? DBNull.Value);
        command.Parameters.AddWithValue("@cwd", (object?)cwd ?? DBNull.Value);
        command.Parameters.AddWithValue("@started", startedAt);
        command.Parameters.AddWithValue("@last", (object?)lastActivity ?? DBNull.Value);
        command.Parameters.AddWithValue("@messages", messageCount);
        command.Parameters.AddWithValue("@input", input);
        command.Parameters.AddWithValue("@output", output);
        command.Parameters.AddWithValue("@cache", cacheRead);
        command.Parameters.AddWithValue("@reasoning", reasoning);
        command.Parameters.AddWithValue("@hidden", hidden);
        command.Parameters.AddWithValue("@archived", archived);
        command.Parameters.AddWithValue("@parent", (object?)parent ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static void AddAdmission(string path, string sessionId, string status)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO session_admissions (target_session_id, status) VALUES (@id, @status);";
        command.Parameters.AddWithValue("@id", sessionId);
        command.Parameters.AddWithValue("@status", status);
        command.ExecuteNonQuery();
    }
}
