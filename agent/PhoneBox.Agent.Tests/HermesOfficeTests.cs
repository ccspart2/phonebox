using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhoneBox.Agent;
using Xunit;

public sealed class HermesOfficeTests : IDisposable
{
    private const double NowSeconds = 1_800_000_000;
    private const long NowMs = (long)NowSeconds * 1000;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pb-hermes-office-" + Guid.NewGuid());

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void OffReturnsNull()
    {
        var snap = HermesOffice.Build(new HermesConfig { Office = false }, _root, NowMs);
        Assert.Null(snap);
    }

    [Fact]
    public void ReadsAgentTotalsAndKanbanCounts()
    {
        Directory.CreateDirectory(_root);
        var db = Path.Combine(_root, "profiles", "alpha", "state.db");
        Directory.CreateDirectory(Path.GetDirectoryName(db)!);
        CreateStore(db);
        InsertSession(db, "s1", model: "m", input: 10, output: 5, cost: 1.25, lastActivity: NowSeconds - 30);

        var boardDir = Path.Combine(_root, "kanban", "boards", "b1");
        Directory.CreateDirectory(boardDir);
        File.WriteAllText(Path.Combine(boardDir, "board.json"), "{\"name\":\"Board One\",\"icon\":\"☿\"}");
        var bdb = Path.Combine(boardDir, "kanban.db");
        CreateBoard(bdb);
        InsertTask(bdb, "t1", "todo", "Do thing", "alpha", 2);
        InsertTask(bdb, "t2", "done", "Done thing", "alpha", 1);
        InsertTask(bdb, "t3", "blocked", "Blocked thing", "alpha", 3);

        var snap = HermesOffice.Read(_root, titles: false, nowMs: NowMs);
        Assert.Single(snap.Agents);
        var a = snap.Agents[0];
        Assert.Equal("alpha", a.Name);
        Assert.Equal(15, a.Tokens);
        Assert.Equal(1.25, a.Cost);
        Assert.Equal(1, a.Sessions);
        Assert.Equal("offline", a.Status); // no gateway_state.json

        Assert.Single(snap.Boards);
        var b = snap.Boards[0];
        Assert.Equal("Board One", b.Name);
        Assert.Equal(1, b.Counts["todo"]);
        Assert.Equal(1, b.Counts["done"]);
        Assert.Equal(1, b.Counts["blocked"]);
        Assert.All(b.Tasks, t => Assert.Null(t.Title));
    }

    [Fact]
    public void TitlesShownOnlyWhenEnabled()
    {
        Directory.CreateDirectory(_root);
        var boardDir = Path.Combine(_root, "kanban", "boards", "b1");
        Directory.CreateDirectory(boardDir);
        File.WriteAllText(Path.Combine(boardDir, "board.json"), "{\"name\":\"Board One\"}");
        var bdb = Path.Combine(boardDir, "kanban.db");
        CreateBoard(bdb);
        InsertTask(bdb, "t1", "todo", "SECRET TITLE", "alpha", 2);

        var off = HermesOffice.Read(_root, titles: false, nowMs: NowMs);
        Assert.Null(off.Boards[0].Tasks[0].Title);
        Assert.DoesNotContain("SECRET TITLE", JsonSerializer.Serialize(off));

        var on = HermesOffice.Read(_root, titles: true, nowMs: NowMs);
        Assert.Equal("SECRET TITLE", on.Boards[0].Tasks[0].Title);
    }

    private static void CreateStore(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE sessions (
                id TEXT PRIMARY KEY, source TEXT, model TEXT, title TEXT, cwd TEXT,
                started_at REAL, last_activity_at REAL, ended_at REAL, message_count INTEGER,
                input_tokens INTEGER, output_tokens INTEGER, cache_read_tokens INTEGER,
                reasoning_tokens INTEGER, hidden INTEGER NOT NULL DEFAULT 0,
                archived INTEGER NOT NULL DEFAULT 0, parent_session_id TEXT,
                profile_name TEXT, actual_cost_usd REAL, estimated_cost_usd REAL);
            """;
        command.ExecuteNonQuery();
    }

    private static void InsertSession(string path, string id, string? model = "m", long input = 0, long output = 0,
        double cost = 0, double? lastActivity = null)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sessions (id, model, started_at, last_activity_at, message_count,
                input_tokens, output_tokens, hidden, archived, actual_cost_usd)
            VALUES (@id, @model, @started, @last, 1, @input, @output, 0, 0, @cost);
            """;
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@model", (object?)model ?? DBNull.Value);
        command.Parameters.AddWithValue("@started", NowSeconds - 600);
        command.Parameters.AddWithValue("@last", (object?)lastActivity ?? DBNull.Value);
        command.Parameters.AddWithValue("@input", input);
        command.Parameters.AddWithValue("@output", output);
        command.Parameters.AddWithValue("@cost", cost);
        command.ExecuteNonQuery();
    }

    private static void CreateBoard(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE tasks (
                id TEXT PRIMARY KEY, title TEXT, status TEXT, assignee TEXT, priority INTEGER,
                created_at REAL, started_at REAL, completed_at REAL);
            """;
        command.ExecuteNonQuery();
    }

    private static void InsertTask(string path, string id, string status, string title, string? assignee, int priority)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO tasks (id, title, status, assignee, priority, created_at) VALUES (@id, @title, @status, @assignee, @priority, @created);";
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@title", title);
        command.Parameters.AddWithValue("@status", status);
        command.Parameters.AddWithValue("@assignee", (object?)assignee ?? DBNull.Value);
        command.Parameters.AddWithValue("@priority", priority);
        command.Parameters.AddWithValue("@created", NowSeconds);
        command.ExecuteNonQuery();
    }
}
