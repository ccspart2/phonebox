using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// How full a Claude Code chat's context window is, from the file PhoneBox's status line saves for it
/// (&lt;config folder&gt;/phonebox/context/&lt;sessionId&gt;.json, see tools/claude-context-statusline.sh).
/// </summary>
public sealed class ClaudeContextTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pb-context-" + Guid.NewGuid());
    private string ClaudeDir => Path.Combine(_root, ".claude");

    public ClaudeContextTests() => Directory.CreateDirectory(Path.Combine(ClaudeDir, "sessions"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void Session(string sessionId, int pid = 4242) => File.WriteAllText(Path.Combine(ClaudeDir, "sessions", pid + ".json"),
        JsonSerializer.Serialize(new { pid, sessionId, cwd = "/Users/test/api", status = "busy", updatedAt = 1_700_000_000_000 }));

    // what Claude Code hands its status line, trimmed to the parts that matter here (and one that must not leak)
    private void StatusLine(string sessionId, string contextWindow)
    {
        var dir = Directory.CreateDirectory(Path.Combine(ClaudeDir, "phonebox", "context")).FullName;
        File.WriteAllText(Path.Combine(dir, sessionId + ".json"),
            $$"""{"session_id":"{{sessionId}}","transcript_path":"/Users/test/.claude/projects/x/{{sessionId}}.jsonl","cwd":"/Users/test/api","model":{"id":"claude-test","display_name":"Test"},"context_window":{{contextWindow}}}""");
    }

    private const string Window = """
        {"total_input_tokens":512000,"total_output_tokens":9000,"context_window_size":200000,
         "current_usage":{"input_tokens":12,"output_tokens":300,"cache_creation_input_tokens":1500,"cache_read_input_tokens":82488},
         "used_percentage":42.4,"remaining_percentage":57.6}
        """;

    private AgentSession Read() => Assert.Single(SessionMonitor.ReadClaude(_root, pid => pid == 4242));

    [Fact]
    public void TheStatusLineFileGivesThePercentTheTokensInUseAndTheWindow()
    {
        Session("aaaa-1111");
        StatusLine("aaaa-1111", Window);
        var s = Read();
        Assert.Equal(42, s.ContextPercent);
        Assert.Equal(84_000, s.LastInputTokens); // input + cache creation + cache read of the last request
        Assert.Equal(200_000, s.ContextWindow);

        var json = JsonSerializer.Serialize(s, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"contextPercent\":42", json);
        Assert.DoesNotContain("transcript", json); // only the context window part is read
    }

    [Fact]
    public void NoFileOrNoReplyYetGivesNoFigures()
    {
        Session("bbbb-2222");
        var s = Read();
        Assert.Null(s.ContextPercent);
        Assert.Null(s.LastInputTokens);
        Assert.Null(s.ContextWindow);

        // a fresh chat: Claude Code knows the window but gives no percent before the first reply
        StatusLine("bbbb-2222", """{"context_window_size":200000,"current_usage":null,"used_percentage":null}""");
        Assert.Null(Read().ContextPercent);
    }

    [Fact]
    public void AnUpdatedFileIsReadAgain()
    {
        Session("cccc-3333");
        StatusLine("cccc-3333", Window);
        Assert.Equal(42, Read().ContextPercent);

        var file = Path.Combine(ClaudeDir, "phonebox", "context", "cccc-3333.json");
        StatusLine("cccc-3333", """{"context_window_size":1000000,"current_usage":{"input_tokens":950000},"used_percentage":95}""");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5)); // a new write time even on a coarse clock
        var s = Read();
        Assert.Equal(95, s.ContextPercent);
        Assert.Equal(950_000, s.LastInputTokens);
        Assert.Equal(1_000_000, s.ContextWindow);
    }

    [Theory]
    [InlineData("""{"used_percentage":180}""", 100)]
    [InlineData("""{"used_percentage":-3}""", 0)]
    [InlineData("""{"used_percentage":7}""", 7)]
    public void ThePercentStaysBetweenZeroAndAHundredAndMissingCountsAreLeftOut(string window, int expected)
    {
        Session("dddd-4444");
        StatusLine("dddd-4444", window);
        var s = Read();
        Assert.Equal(expected, s.ContextPercent);
        Assert.Null(s.LastInputTokens);
        Assert.Null(s.ContextWindow);
    }

    [Fact]
    public void ABrokenFileStillShowsTheSession()
    {
        Session("eeee-5555");
        var dir = Directory.CreateDirectory(Path.Combine(ClaudeDir, "phonebox", "context")).FullName;
        File.WriteAllText(Path.Combine(dir, "eeee-5555.json"), "{\"context_window\":{\"used_perc");
        var s = Read();
        Assert.Equal("busy", s.Status);
        Assert.Null(s.ContextPercent);
    }

    [Theory]
    [InlineData("../../escape")]
    [InlineData("a/b")]
    [InlineData("")]
    public void AnIdThatIsNotAPlainNameIsNeverUsedAsAPath(string id)
    {
        // a file the id would reach if it were taken as a path
        File.WriteAllText(Path.Combine(ClaudeDir, "escape.json"), $$"""{"context_window":{{Window}}}""");
        Assert.Null(SessionMonitor.ReadClaudeContext(ClaudeDir, id));
    }
}
