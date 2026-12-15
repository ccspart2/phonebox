using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// An extra Claude account's card takes the 5-hour and weekly figures Claude Code last gave its status line
/// (&lt;config folder&gt;/phonebox/context/*.json) when they are newer than the usage endpoint's reading.
/// </summary>
public sealed class ClaudeStatusLineLimitsTests : IDisposable
{
    private const long Hour = 3_600_000;
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-statusline-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static byte[] StatusLine(double five, long fiveAt, double week, long weekAt) => Encoding.UTF8.GetBytes(
        """{"session_id":"x","context_window":{"used_percentage":9},"rate_limits":{"five_hour":{"used_percentage":""" + five
        + ""","resets_at":""" + fiveAt + """},"seven_day":{"used_percentage":""" + week + ""","resets_at":""" + weekAt + "}}}");

    private static QuotaProvider Card(long? updatedAt, string? error = null) => new("claude@personal", "Claude · personal", "Pro",
    [
        new QuotaLimit("5-hour session", 0, 1_000_000, 18_000, "normal", DeltaPercent: -3),
        new QuotaLimit("Weekly", 15, 2_000_000, 604_800, "normal"),
    ], "Extra usage on · 1%", updatedAt, error);

    [Fact]
    public void ReadsBothWindowsWithResetTimesInMilliseconds()
    {
        var r = ClaudeStatusLineLimits.Parse(StatusLine(25, 1_797_315_600, 18, 1_797_822_000), 42);
        Assert.Equal(new ClaudeStatusLineLimits.Reading(25, 1_797_315_600_000, 18, 1_797_822_000_000, 42), r);
    }

    [Theory]
    [InlineData("""{"context_window":{"used_percentage":9}}""")] // an Enterprise or API sign-in: no rate_limits
    [InlineData("""{"rate_limits":{}}""")]
    [InlineData("""{"rate_limits":{"five_hour":{"used_percentage":"lots"}}}""")]
    [InlineData("""not json""")]
    [InlineData("""[1,2]""")]
    public void NoWindowsIsNoReading(string json) => Assert.Null(ClaudeStatusLineLimits.Parse(Encoding.UTF8.GetBytes(json), 42));

    [Fact]
    public void ANewerReadingReplacesTheWindowsAndClearsTheError()
    {
        var reading = new ClaudeStatusLineLimits.Reading(25, 3_000_000, 18, 4_000_000, WrittenMs: 2_000);
        var card = ClaudeStatusLineLimits.Apply(Card(1_000, "Anthropic is limiting quota checks; trying again at 22:31"), reading);

        Assert.Equal(2_000, card.UpdatedAt);
        Assert.Null(card.Error);
        Assert.Equal("Extra usage on · 1%", card.Extra);
        Assert.Equal([("5-hour session", 25d, 3_000_000L), ("Weekly", 18d, 4_000_000L)],
            card.Limits.Select(l => (l.Label, l.Percent, l.ResetsAt!.Value)));
        Assert.Null(card.Limits[0].DeltaPercent); // the endpoint's pace was for the old figure
    }

    [Fact]
    public void AnOlderReadingLeavesTheCardAlone()
    {
        var card = Card(5_000, "x");
        Assert.Same(card, ClaudeStatusLineLimits.Apply(card, new ClaudeStatusLineLimits.Reading(25, 3_000_000, 18, 4_000_000, 4_000)));
        Assert.Same(card, ClaudeStatusLineLimits.Apply(card, null));
    }

    [Fact]
    public void ACardWithoutTheWindowsGetsThemInOrderAndAHighFigureIsAWarning()
    {
        var bare = new QuotaProvider("claude@x", "Claude · x", "", [], null, null, "Token expired");
        var card = ClaudeStatusLineLimits.Apply(bare, new ClaudeStatusLineLimits.Reading(85, 3_000_000, 100, 4_000_000, 2_000));
        Assert.Equal([("5-hour session", "warning", 18_000L), ("Weekly", "critical", 604_800L)],
            card.Limits.Select(l => (l.Label, l.Severity, l.WindowSec!.Value)));
    }

    [Fact]
    public async Task AnExtraAccountsCardShowsTheNewestStatusLineOfItsFolder()
    {
        var personal = Directory.CreateDirectory(Path.Combine(_dir, "personal")).FullName;
        var context = Directory.CreateDirectory(Path.Combine(personal, "phonebox", "context")).FullName;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var resets = now / 1000 + 3600;
        File.WriteAllBytes(Path.Combine(context, "old.json"), StatusLine(5, resets, 10, resets + 86_400));
        File.SetLastWriteTimeUtc(Path.Combine(context, "old.json"), DateTime.UtcNow.AddMinutes(-30));
        File.WriteAllBytes(Path.Combine(context, "new.json"), StatusLine(25, resets, 18, resets + 86_400));
        File.WriteAllText(Path.Combine(context, "newest-no-limits.json"), """{"context_window":{"used_percentage":9}}""");

        var agent = new QuotaMonitor(NullLogger<QuotaMonitor>.Instance)
        {
            ClaudeCachePath = Path.Combine(_dir, "claude-quota.json"),
            CredentialsPath = Path.Combine(_dir, "credentials.json"),
            ReadKeychain = () => null,
        };
        await agent.ExtraClaudeTickAsync([new() { Label = "personal", Dir = personal }], now, default);

        var card = Assert.Single(agent.Snapshot(now + Hour / 60), p => p.Id == "claude@personal");
        Assert.Null(card.Error); // no sign-in file here, but the figures are Claude Code's own
        Assert.Equal([25d, 18d], card.Limits.Select(l => l.Percent));
    }
}
