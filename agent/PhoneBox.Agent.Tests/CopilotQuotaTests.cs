using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

public sealed class CopilotQuotaTests : IDisposable
{
    private const string Token = "test-only-github-token";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pb-copilot-" + Guid.NewGuid());
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    // Quota-only excerpts of responses recorded in junhoyeo/tokscale#947 and stablyai/orca#56769.
    private const string Paid = """
        {"copilot_plan":"business","token_based_billing":true,"quota_snapshots":{
          "premium_interactions":{"percent_remaining":59.9,"remaining":5996,"entitlement":10000}
        }}
        """;
    private const string Free = """
        {"access_type_sku":"free_limited_copilot","copilot_plan":"individual","quota_reset_date":"2027-01-01",
         "quota_snapshots":{
          "premium_interactions":{"has_quota":false,"entitlement":0,"remaining":0,"percent_remaining":0},
          "chat":{"entitlement":200,"remaining":200},
          "completions":{"entitlement":2000,"remaining":2000}
        }}
        """;

    [Fact]
    public void ARecordedPaidReadingUsesGitHubsPercentageAheadOfTheCounts()
    {
        var reading = QuotaMonitor.ParseCopilotQuota(Paid, Now.ToUnixTimeMilliseconds());
        Assert.NotNull(reading);
        var premium = Assert.Single(reading.Limits);
        Assert.Equal("Premium requests", premium.Label);
        Assert.Equal(40.1, premium.Percent, precision: 6);
    }

    [Fact]
    public void ARecordedFreeReadingShowsTheLimitedWindowsAndTheirResetButNoPremiumAllowance()
    {
        var reading = QuotaMonitor.ParseCopilotQuota(Free, Now.ToUnixTimeMilliseconds());
        Assert.NotNull(reading);
        Assert.Equal(["Chat", "Completions"], reading.Limits.Select(l => l.Label));
        Assert.All(reading.Limits, limit =>
        {
            Assert.Equal(0, limit.Percent);
            Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), limit.ResetsAt);
        });
    }

    [Fact]
    public void OverageIsFullUsageAndAnUnlimitedWindowIsNotShown()
    {
        const string json = """
            {"quota_reset_date":"2027-01-01T00:00:00Z","quota_snapshots":{
              "premium_interactions":{"entitlement":20000,"remaining":-6,"percent_remaining":0,"unlimited":false},
              "chat":{"unlimited":true,"percent_remaining":100}
            }}
            """;
        var reading = QuotaMonitor.ParseCopilotQuota(json, Now.ToUnixTimeMilliseconds());
        Assert.NotNull(reading);
        var premium = Assert.Single(reading.Limits);
        Assert.Equal(100, premium.Percent);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), premium.ResetsAt);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, Paid, null)]
    [InlineData(HttpStatusCode.OK, """{"quota_snapshots":{"premium_interactions":{"entitlement":300,"percent_remaining":"changed"}}}""",
        "GitHub did not report usable Copilot quotas.")]
    [InlineData(HttpStatusCode.OK, "<html>unexpected</html>", "GitHub did not report usable Copilot quotas.")]
    [InlineData(HttpStatusCode.Forbidden, Token, "GitHub refused the Copilot quota request.")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "GitHub refused the Copilot quota request.")]
    [InlineData(HttpStatusCode.Redirect, "", "GitHub refused the Copilot quota request.")]
    public async Task EveryOutcomeWaitsFiveMinutesAndKeepsTheCredentialOutOfPhoneData(HttpStatusCode status, string body, string? error)
    {
        var store = Store();
        Configure(store, """["copilot"]""", """{"provider":"copilot"}""");
        var clock = new Clock();
        var handler = new Api(status, body);
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = handler,
            ReadCopilotToken = _ => Task.FromResult<string?>(Token),
            CopilotClock = clock,
        };

        await monitor.CopilotTickAsync(default);
        var reading = Assert.Single(monitor.Snapshot(Now.ToUnixTimeMilliseconds()));
        Assert.Equal(error, reading.Error);
        if (error is not null) Assert.Empty(reading.Limits);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(new { Settings = store.Get().ToPublic(), Quotas = monitor.Snapshot() }));
        Assert.DoesNotContain(Token, File.ReadAllText(Path.Combine(_dir, "config.json")));

        clock.Elapsed = TimeSpan.FromMinutes(5) - TimeSpan.FromMilliseconds(1);
        await monitor.CopilotTickAsync(default);
        Assert.Equal(1, handler.Calls);
        clock.Elapsed += TimeSpan.FromMilliseconds(1);
        await monitor.CopilotTickAsync(default);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(null, true, "quotaring", """{"provider":"copilot"}""", false)]
    [InlineData("""["claude"]""", true, "quotas", """{"providers":["copilot"]}""", false)]
    [InlineData("""["copilot"]""", false, "codexbar", """{}""", false)]
    [InlineData("""["copilot"]""", true, "clock", """{"status":false}""", false)]
    [InlineData("""["copilot"]""", true, "quotas", """{"providers":["claude"]}""", false)]
    [InlineData("""["copilot"]""", true, "quotas", """{}""", true)]
    [InlineData("""["copilot"]""", true, "quotaring", """{"provider":"copilot"}""", true)]
    public async Task OnlyAnOptedInVisibleProviderEvenReadsTheCliCredential(string? providers, bool pageEnabled, string widget, string options, bool wanted)
    {
        var store = Store();
        Configure(store, providers, options, pageEnabled, widget);
        int reads = 0;
        var handler = new Api(HttpStatusCode.OK, Paid);
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = handler,
            ReadCopilotToken = _ => { reads++; return Task.FromResult<string?>(null); },
        };

        await monitor.CopilotTickAsync(default);
        Assert.Equal(wanted ? 1 : 0, reads);
        Assert.Equal(0, handler.Calls);
        if (wanted) Assert.Contains("gh auth login", Assert.Single(monitor.Snapshot()).Error);
        else Assert.Empty(monitor.Snapshot());
    }

    [Fact]
    public async Task OptingOutDuringTheCliCallPreventsTheRequest()
    {
        var store = Store();
        const string options = """{"provider":"copilot"}""";
        Configure(store, """["copilot"]""", options);
        var handler = new Api(HttpStatusCode.OK, Paid);
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = handler,
            ReadCopilotToken = _ =>
            {
                Configure(store, """["claude"]""", options);
                return Task.FromResult<string?>(Token);
            },
        };
        await monitor.CopilotTickAsync(default);
        Assert.Equal(0, handler.Calls);
        Assert.Empty(monitor.Snapshot());
    }

    [Fact]
    public async Task ReenablingRestoresTheHiddenReadingWithoutBypassingThePollInterval()
    {
        var store = Store();
        const string options = """{"provider":"copilot"}""";
        Configure(store, """["copilot"]""", options);
        var clock = new Clock();
        var handler = new Api(HttpStatusCode.OK, Paid);
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = handler,
            ReadCopilotToken = _ => Task.FromResult<string?>(Token),
            CopilotClock = clock,
        };
        var now = Now.ToUnixTimeMilliseconds();
        await monitor.CopilotTickAsync(default);
        var reading = Assert.Single(monitor.Snapshot(now));
        Assert.Null(reading.Error);

        clock.Elapsed = TimeSpan.FromMinutes(1);
        Configure(store, """["claude"]""", options);
        await monitor.CopilotTickAsync(default);
        Assert.Empty(monitor.Snapshot(now));
        Assert.Equal(1, handler.Calls);

        clock.Elapsed = TimeSpan.FromMinutes(2);
        Configure(store, """["copilot"]""", options);
        await monitor.CopilotTickAsync(default);
        Assert.Equal(reading, Assert.Single(monitor.Snapshot(now)));
        Assert.Equal(1, handler.Calls);

        clock.Elapsed = TimeSpan.FromMinutes(5);
        await monitor.CopilotTickAsync(default);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task OptingOutDuringTheRequestCancelsItAndKeepsItsAnswerOutEvenAfterAQuickReEnable()
    {
        var store = Store();
        const string options = """{"provider":"copilot"}""";
        Configure(store, """["copilot"]""", options);
        var clock = new Clock();
        var handler = new Api(HttpStatusCode.OK, Paid);
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = handler,
            ReadCopilotToken = _ => Task.FromResult<string?>(Token),
            CopilotClock = clock,
        };
        var now = Now.ToUnixTimeMilliseconds();
        await monitor.CopilotTickAsync(default);
        var before = Assert.Single(monitor.Snapshot(now));

        clock.Elapsed = TimeSpan.FromMinutes(5);
        handler.Body = Free;
        handler.Hold = new();
        var tick = monitor.CopilotTickAsync(default);
        var request = await handler.Hold.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Configure(store, """["claude"]""", options);
        Configure(store, """["copilot"]""", options);
        await tick.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(request.IsCancellationRequested);

        Assert.Equal(2, handler.Calls);
        Assert.Equal(before, Assert.Single(monitor.Snapshot(now)));
        handler.Hold = null;
        clock.Elapsed = TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1);
        await monitor.CopilotTickAsync(default);
        Assert.Equal(2, handler.Calls);
        clock.Elapsed += TimeSpan.FromMilliseconds(1);
        await monitor.CopilotTickAsync(default);
        Assert.Equal(3, handler.Calls);
        Assert.Equal(["Chat", "Completions"], Assert.Single(monitor.Snapshot(now)).Limits.Select(l => l.Label));
    }

    [Fact]
    public async Task AQuickOffAndOnWhileTheAnswerIsPublishedPutsTheEarlierReadingBack()
    {
        var store = Store();
        const string options = """{"provider":"copilot"}""";
        Configure(store, """["copilot"]""", options);
        var clock = new Clock();
        var handler = new Api(HttpStatusCode.OK, Paid);
        bool arm = false;
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = handler,
            ReadCopilotToken = _ =>
            {
                if (arm) clock.OnNextTimestamp = () =>
                {
                    Configure(store, """["claude"]""", options);
                    Configure(store, """["copilot"]""", options);
                };
                return Task.FromResult<string?>(Token);
            },
            CopilotClock = clock,
        };
        var now = Now.ToUnixTimeMilliseconds();
        await monitor.CopilotTickAsync(default);
        var before = Assert.Single(monitor.Snapshot(now));

        clock.Elapsed = TimeSpan.FromMinutes(5);
        handler.Body = Free;
        arm = true;
        await monitor.CopilotTickAsync(default);
        Assert.Null(clock.OnNextTimestamp);
        Assert.Equal(2, handler.Calls);
        Assert.Equal(before, Assert.Single(monitor.Snapshot(now)));
    }

    [Fact]
    public async Task AQuickOffAndOnDuringTheCliCallStillSendsNothingAndDoesNotDelayTheNextPoll()
    {
        var store = Store();
        const string options = """{"provider":"copilot"}""";
        Configure(store, """["copilot"]""", options);
        var handler = new Api(HttpStatusCode.OK, Paid);
        bool toggle = true;
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = handler,
            ReadCopilotToken = _ =>
            {
                if (toggle)
                {
                    Configure(store, """["claude"]""", options);
                    Configure(store, """["copilot"]""", options);
                }
                return Task.FromResult<string?>(Token);
            },
            CopilotClock = new Clock(),
        };
        await monitor.CopilotTickAsync(default);
        Assert.Equal(0, handler.Calls);
        Assert.Empty(monitor.Snapshot());

        toggle = false;
        await monitor.CopilotTickAsync(default);
        Assert.Equal(1, handler.Calls);
        Assert.Null(Assert.Single(monitor.Snapshot()).Error);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task OnlyFreshCodexBarDataOverridesANativeReadingOrError(HttpStatusCode status)
    {
        long now = Now.ToUnixTimeMilliseconds();
        var store = Store();
        const string options = """{"provider":"copilot"}""";
        Configure(store, """["copilot"]""", options);
        using var monitor = new QuotaMonitor(store, NullLogger<QuotaMonitor>.Instance)
        {
            HttpHandler = new Api(status, Paid),
            ReadCopilotToken = _ => Task.FromResult<string?>(Token),
            CopilotClock = new Clock(),
        };
        await monitor.CopilotTickAsync(default);
        var local = Assert.Single(monitor.Snapshot(now));
        var external = new QuotaProvider("copilot", "Copilot", "", [new("Premium requests", 25, null, null, "normal")],
            null, now, null, Source: "codexbar");

        monitor.SetStateForTest(external: [external]);
        Assert.Equal(external, Assert.Single(monitor.Snapshot(now)));
        Assert.Equal(local, Assert.Single(monitor.Snapshot(now + CodexBar.FreshExternalMs + 1)));

        Configure(store, """["claude"]""", options);
        Assert.Equal(external, Assert.Single(monitor.Snapshot(now)));
    }

    private ConfigStore Store()
    {
        Directory.CreateDirectory(_dir);
        return new ConfigStore(Path.Combine(_dir, "config.json"));
    }

    private static void Configure(ConfigStore store, string? providers, string options, bool enabled = true, string type = "quotaring")
    {
        var codexBar = providers is null ? "{}" : $$"""{"providers":{{providers}} }""";
        Assert.Null(store.Save($$$"""
            {"codexBar":{{{codexBar}}},"pages":[
              {"id":"home","title":"Home","enabled":true,"widgets":[]},
              {"id":"p","title":"P","enabled":{{{(enabled ? "true" : "false")}}},
               "widgets":[{"id":"w","type":"{{{type}}}","x":0,"y":0,"w":4,"h":4,"options":{{{options}}}}]}
            ]}
            """));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Elapsed { get; set; }
        // Runs once, at the next timestamp read; the tick reads one while it publishes its answer.
        public Action? OnNextTimestamp { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp()
        {
            var hook = OnNextTimestamp;
            OnNextTimestamp = null;
            hook?.Invoke();
            return Elapsed.Ticks;
        }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Api(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string Body { get; set; } = body;
        // When set, the request waits here until it is cancelled; the task gives the test the request's token.
        public TaskCompletionSource<CancellationToken>? Hold { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.github.com/copilot_internal/user", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);
            if (Hold is { } hold)
            {
                hold.TrySetResult(cancellationToken);
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            return new HttpResponseMessage(status) { Content = new StringContent(Body) };
        }
    }
}
