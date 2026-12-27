using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using PhoneBox.Agent;
using Xunit;

public sealed class JiraMonitorTests : IDisposable
{
    private const string Site = "https://example.atlassian.net";
    private const string Email = "me@example.com";
    private const string Token = "ATATT-secret-0123456789=AB";
    private const string CloudId = "11111111-2222-3333-4444-555555555555";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pb-jira-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTime _time = new(DateTimeOffset.Parse("2026-12-08T12:00:00Z"));
    private readonly FakeJira _jira = new();
    private readonly ListLogger<JiraMonitor> _log = new();

    public JiraMonitorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string Json(bool enabled = true, string? site = Site, string? email = Email, string? token = Token, bool scoped = true,
        string source = "jira", bool pageEnabled = true, bool open = false) =>
        JsonSerializer.Serialize(new
        {
            jira = new { enabled, site, email, token, scoped },
            pages = new[]
            {
                new { id = "home", title = "Home", enabled = true, widgets = Array.Empty<object>() },
                new { id = "p", title = "P", enabled = pageEnabled, widgets = new object[]
                {
                    new { id = "t", type = "trello", x = 0, y = 0, w = 4, h = 4, options = new { source, openIssue = open } },
                    new { id = "other", type = "trello", x = 4, y = 0, w = 4, h = 4, options = new { source } },
                } },
            },
        });

    private (ConfigStore Store, JiraMonitor Monitor, List<Uri> Opened) Start(string json)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        var store = new ConfigStore(path);
        var opened = new List<Uri>();
        return (store, new JiraMonitor(store, _log, _jira, _time) { Opener = opened.Add }, opened);
    }

    private static int _saves;

    private static void Save(ConfigStore store, string json)
    {
        File.WriteAllText(store.Path, json);
        // a stamp no save before had, so the store reads it again: on Windows two quick saves can carry the same time
        File.SetLastWriteTimeUtc(store.Path, DateTime.UtcNow.AddSeconds(5 * Interlocked.Increment(ref _saves)));
    }

    private static Task Tick(JiraMonitor monitor) => monitor.Tick(CancellationToken.None);

    private static JiraSnapshot Shown(JiraMonitor monitor) => monitor.Board(null, "p/t")!.Snapshot;

    private static bool Open(JiraMonitor monitor, string widget, string? key) => monitor.Open(null, widget, key, monitor.Board(null, widget)?.List);

    // ---------------------------------------------------------------- when and where it asks

    [Fact]
    public async Task NothingIsSentWhileJiraIsOffOrNoTaskBoardShowsIt()
    {
        foreach (var json in new[] { Json(enabled: false), Json(source: "trello"), Json(pageEnabled: false) })
            await Tick(Start(json).Monitor);
        Assert.Empty(_jira.Calls);
    }

    [Theory]
    [InlineData(null, Email, Token)]
    [InlineData("http://example.atlassian.net", Email, Token)]
    [InlineData("https://jira.example.com", Email, Token)]
    [InlineData(Site, null, Token)]
    [InlineData(Site, "me:x@example.com", Token)]
    [InlineData(Site, Email, null)]
    [InlineData(Site, Email, "two words here")]
    public async Task NothingIsSentWithoutAUsableSiteEmailAndToken(string? site, string? email, string? token)
    {
        var (_, monitor, _) = Start(Json(site: site, email: email, token: token));
        await Tick(monitor);
        Assert.Empty(_jira.Calls);
        Assert.Equal("setup", Shown(monitor).ErrorKind);
    }

    [Fact]
    public async Task ATokenWithScopesGoesToTheGatewayAndNeverToTheSite()
    {
        var (_, monitor, _) = Start(Json());
        await Tick(monitor);
        Assert.Equal(2, _jira.Calls.Count);
        Assert.Equal((HttpMethod.Get, Site + "/_edge/tenant_info", null), (_jira.Calls[0].Method, _jira.Calls[0].Uri.AbsoluteUri, _jira.Calls[0].Auth));
        var search = _jira.Calls[1];
        Assert.Equal(HttpMethod.Get, search.Method);
        Assert.StartsWith("https://api.atlassian.com/ex/jira/" + CloudId + "/rest/api/3/search/jql?", search.Uri.AbsoluteUri);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Email + ":" + Token)), search.Auth);
        Assert.Contains("jql=" + Uri.EscapeDataString(JiraMonitor.Query) + "&", search.Uri.AbsoluteUri);
        Assert.Contains("&fields=summary,status,priority,duedate&", search.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task ATokenWithoutScopesGoesToTheSiteOnly()
    {
        var (_, monitor, _) = Start(Json(scoped: false));
        await Tick(monitor);
        Assert.StartsWith(Site + "/rest/api/3/search/jql?", Assert.Single(_jira.Calls).Uri.AbsoluteUri);
    }

    [Fact]
    public async Task ItReadsEveryFiveMinutes()
    {
        var (_, monitor, _) = Start(Json(scoped: false));
        await Tick(monitor);
        _time.Now += TimeSpan.FromMinutes(4);
        await Tick(monitor);
        Assert.Single(_jira.Calls);
        _time.Now += TimeSpan.FromMinutes(1);
        await Tick(monitor);
        Assert.Equal(2, _jira.Calls.Count);
    }

    // ---------------------------------------------------------------- what comes of it

    [Fact]
    public async Task ThePhoneGetsTheFiveFieldsSoonestDueFirst()
    {
        _jira.Pages = [[Issue("AB-1", "No date", null), Issue("AB-2", "Later", "2026-12-20"), Issue("AB-3", "First", "2026-12-09"), Issue("not a key", "x", null)]];
        var (_, monitor, _) = Start(Json());
        await Tick(monitor);
        var board = monitor.Board(null, "p/t")!;
        Assert.True(board.Snapshot.Connected);
        Assert.Equal(["AB-3", "AB-2", "AB-1"], board.Snapshot.Issues.Select(i => i.Key));
        Assert.Equal(new JiraIssue("AB-3", "First", "In Progress", "High", "2026-12-09"), board.Snapshot.Issues[0]);
        var json = JsonSerializer.Serialize(board);
        foreach (var secret in new[] { "example", Token, CloudId, "never shown", "Somebody" }) Assert.DoesNotContain(secret, json);
    }

    [Fact]
    public async Task ItFollowsThePagesUpToTheCap()
    {
        _jira.Pages = [.. Enumerable.Range(0, 9).Select(p => Enumerable.Range(0, 60).Select(i => Issue($"AB-{p * 60 + i + 1}", "x", null)).ToArray())];
        var (_, monitor, _) = Start(Json(scoped: false));
        await Tick(monitor);
        Assert.Equal(JiraMonitor.MaxIssues, Shown(monitor).Issues.Count);
        Assert.Equal(4, _jira.Calls.Count); // 60 a page: the fourth one reaches 200
        Assert.Contains("nextPageToken=page%3D1", _jira.Calls[1].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task PagesWithFewIssuesEndAfterAFewRequests()
    {
        _jira.Pages = [.. Enumerable.Range(1, 20).Select(p => new[] { Issue("AB-" + p, "x", null) })];
        var (_, monitor, _) = Start(Json(scoped: false));
        await Tick(monitor);
        Assert.Equal(JiraMonitor.MaxPages, _jira.Calls.Count);
    }

    [Fact]
    public async Task NoFurtherPageIsAskedForOnceJiraIsTurnedOff()
    {
        _jira.Pages = [[Issue("AB-1", "x", null)], [Issue("AB-2", "x", null)]];
        var (store, monitor, _) = Start(Json(scoped: false));
        _jira.OnSearch = () => Save(store, Json(enabled: false, scoped: false));
        await Tick(monitor);
        Assert.Single(_jira.Calls);
        Assert.Empty(Shown(monitor).Issues);
    }

    // ---------------------------------------------------------------- when it fails

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ARefusedTokenIsNotSentAgainUntilItChanges(HttpStatusCode status)
    {
        var (store, monitor, _) = Start(Json(scoped: false));
        await Tick(monitor);
        Assert.Single(Shown(monitor).Issues);
        _jira.Status = status;
        _time.Now += JiraMonitor.PollEvery;
        await Tick(monitor);
        Assert.Equal(2, _jira.Calls.Count);
        Assert.Equal("refused", Shown(monitor).ErrorKind);
        Assert.Empty(Shown(monitor).Issues);

        _time.Now += TimeSpan.FromHours(2);
        await Tick(monitor);
        Save(store, Json(enabled: false, scoped: false));
        await Tick(monitor);
        Save(store, Json(scoped: false) + " ");
        await Tick(monitor);
        Assert.Equal(2, _jira.Calls.Count); // turning it off and on does not send it again
        Assert.Equal("refused", Shown(monitor).ErrorKind);

        _jira.Status = HttpStatusCode.OK;
        Save(store, Json(scoped: false, token: "another-token-123"));
        await Tick(monitor);
        Assert.Equal(3, _jira.Calls.Count);
        Assert.True(Shown(monitor).Connected);
    }

    [Fact]
    public async Task ARefusalWhileJiraIsOffTakesTheIssuesAtOnce()
    {
        var (store, monitor, opened) = Start(Json(scoped: false, open: true));
        await Tick(monitor);
        var list = monitor.Board(null, "p/t")!;
        Assert.Single(list.Snapshot.Issues);
        _jira.Status = HttpStatusCode.Unauthorized;
        _jira.OnSearch = () => Save(store, Json(enabled: false, scoped: false, open: true));
        _time.Now += JiraMonitor.PollEvery;
        await Tick(monitor);
        Save(store, Json(scoped: false, open: true) + " ");
        Assert.Equal("refused", Shown(monitor).ErrorKind); // on again, before the monitor's next turn
        Assert.Empty(Shown(monitor).Issues);
        Assert.False(Open(monitor, "p/t", "AB-1"));
        Assert.Empty(opened);
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AnotherFailureKeepsTheIssuesAndTriesAgainLater(HttpStatusCode status)
    {
        var (_, monitor, _) = Start(Json(scoped: false));
        await Tick(monitor);
        _jira.Status = status;
        _time.Now += JiraMonitor.PollEvery;
        await Tick(monitor);
        Assert.Equal(("failed", false, 1), (Shown(monitor).ErrorKind, Shown(monitor).Connected, Shown(monitor).Issues.Count));
        _time.Now += TimeSpan.FromSeconds(30);
        await Tick(monitor);
        Assert.Equal(2, _jira.Calls.Count);
        _time.Now += TimeSpan.FromSeconds(31);
        await Tick(monitor);
        Assert.Equal(3, _jira.Calls.Count);
        Assert.All(_jira.Calls, c => Assert.Equal("example.atlassian.net", c.Uri.Host)); // a redirect is not followed
    }

    [Theory]
    [InlineData(10)]
    [InlineData(60)]
    public async Task AWaitJiraAsksForIsKept(int minutes)
    {
        var (_, monitor, _) = Start(Json(scoped: false));
        (_jira.Status, _jira.RetryAfter) = (HttpStatusCode.TooManyRequests, TimeSpan.FromMinutes(minutes));
        await Tick(monitor);
        _time.Now += TimeSpan.FromMinutes(minutes - 1);
        await Tick(monitor);
        Assert.Single(_jira.Calls);
        _time.Now += TimeSpan.FromMinutes(1);
        await Tick(monitor);
        Assert.Equal(2, _jira.Calls.Count);
    }

    [Theory]
    [InlineData("<html>")]
    [InlineData("{}")]
    [InlineData("""{"cloudId":"../../elsewhere"}""")]
    public async Task TheTokenIsNotSentWhenTheSiteGivesNoId(string answer)
    {
        _jira.TenantInfo = answer;
        var (_, monitor, _) = Start(Json());
        await Tick(monitor);
        Assert.Null(Assert.Single(_jira.Calls).Auth);
        Assert.Equal("failed", Shown(monitor).ErrorKind);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AWaitTheSiteAsksForBeforeItsIdIsKeptAndIsNoRefusedToken(HttpStatusCode status)
    {
        (_jira.TenantStatus, _jira.RetryAfter) = (status, TimeSpan.FromMinutes(10));
        var (_, monitor, _) = Start(Json());
        await Tick(monitor);
        Assert.Equal("failed", Shown(monitor).ErrorKind);
        _time.Now += TimeSpan.FromMinutes(9);
        await Tick(monitor);
        Assert.Null(Assert.Single(_jira.Calls).Auth);
        _jira.TenantStatus = HttpStatusCode.OK;
        _time.Now += TimeSpan.FromMinutes(1);
        await Tick(monitor);
        Assert.True(Shown(monitor).Connected);
    }

    [Fact]
    public async Task TheLogNamesNeitherTheAccountNorAnIssue()
    {
        var (_, monitor, opened) = Start(Json(open: true));
        await Tick(monitor);
        Assert.True(Open(monitor, "p/t", "AB-1"));
        Assert.Single(opened);
        _jira.Status = HttpStatusCode.Unauthorized;
        _time.Now += JiraMonitor.PollEvery;
        await Tick(monitor);
        var log = string.Join('\n', _log.Lines);
        Assert.Contains("HTTP 401", log);
        foreach (var secret in new[] { "example", Token, CloudId, "AB-1" }) Assert.DoesNotContain(secret, log);
    }

    // ---------------------------------------------------------------- the phone's side

    [Fact]
    public async Task AnIssueOpensOnlyFromTheListAndOnlyForAWidgetThatAllowsIt()
    {
        var (_, monitor, opened) = Start(Json(open: true));
        Assert.False(Open(monitor, "p/t", "AB-1")); // nothing read yet
        await Tick(monitor);
        Assert.False(Open(monitor, "p/other", "AB-1")); // another widget's option does not count
        Assert.False(Open(monitor, "p/t", "AB-2"));
        Assert.False(Open(monitor, "p/t", null));
        Assert.Empty(opened);
        Assert.True(Open(monitor, "p/t", "AB-1"));
        Assert.Equal(new Uri(Site + "/browse/AB-1"), Assert.Single(opened));
    }

    [Fact]
    public async Task ATapOnTheListOfAnotherSiteOpensNothing()
    {
        var (store, monitor, opened) = Start(Json(open: true));
        await Tick(monitor);
        var old = monitor.Board(null, "p/t")!.List;
        Save(store, Json(site: "https://other.atlassian.net", open: true));
        Assert.False(monitor.Open(null, "p/t", "AB-1", old)); // the new site is saved, its list not read yet
        await Tick(monitor);
        Assert.Single(Shown(monitor).Issues); // the new site has an issue with the same key
        Assert.False(monitor.Open(null, "p/t", "AB-1", old));
        Assert.False(monitor.Open(null, "p/t", "AB-1", null));
        Assert.Empty(opened);
        Assert.True(Open(monitor, "p/t", "AB-1"));
        Assert.Equal(new Uri("https://other.atlassian.net/browse/AB-1"), Assert.Single(opened));
    }

    [Fact]
    public async Task OpeningIsOffByDefaultAndOtherBoardsGetNothing()
    {
        var (_, monitor, opened) = Start(Json());
        await Tick(monitor);
        Assert.False(monitor.Board(null, "p/t")!.CanOpen);
        Assert.False(Open(monitor, "p/t", "AB-1"));
        Assert.Empty(opened);
        Assert.Null(monitor.Board(null, "p/nothing"));
        Assert.Null(monitor.Board(null, null));
        Assert.Null(Start(Json(source: "trello")).Monitor.Board(null, "p/t"));
        Assert.True(Lan.AllowedOverLan(new PathString("/api/jira")));
        Assert.True(Lan.AllowedOverLan(new PathString("/api/jira/open")));
    }

    [Fact]
    public void ABoardWithJiraNeedsNoTrello()
    {
        var (store, _, _) = Start(Json());
        Assert.False(TrelloMonitor.Wanted(store.Get()));
        Assert.True(JiraMonitor.Wanted(store.Get()));
    }

    // ---------------------------------------------------------------- the settings

    [Theory]
    [InlineData("example.atlassian.net", Site)]
    [InlineData(" https://Example.atlassian.net/jira/your-work ", Site)]
    [InlineData("http://example.atlassian.net", null)]
    [InlineData("https://example.atlassian.net:8443", null)]
    [InlineData("https://user@example.atlassian.net", null)]
    [InlineData("https://a.b.atlassian.net", null)]
    [InlineData("https://atlassian.net", null)]
    [InlineData("https://example.atlassian.net.example.org", null)]
    [InlineData("https://jira.example.com", null)]
    [InlineData("", null)]
    public void OnlyASiteOnAtlassianNetIsTaken(string text, string? expected) => Assert.Equal(expected, JiraConfig.CleanSite(text));

    [Fact]
    public void TheTokenIsWriteOnlyAndStaysWithItsSite()
    {
        var page = JsonNode.Parse(Json())!.AsObject();
        JiraConfig.Redact(page);
        Assert.DoesNotContain(Token, page.ToJsonString());
        Assert.True((bool)page["jira"]!["tokenSet"]!);

        var stored = new JiraConfig { Site = Site, Token = Token };
        static AgentConfig With(string? site, string? token) => new() { Jira = new() { Site = site, Token = token } };
        var same = With("example.atlassian.net", null);
        Assert.True(JiraConfig.KeepSecrets(same, stored));
        Assert.Equal(Token, same.Jira.Token);
        var other = With("https://other.atlassian.net", null);
        Assert.False(JiraConfig.KeepSecrets(other, stored));
        Assert.Null(other.Jira.Token);
        Assert.False(JiraConfig.KeepSecrets(With(Site, ""), stored)); // removed
    }

    [Fact]
    public void ThePhonesSettingsHoldNothingOfTheAccount()
    {
        var (store, _, _) = Start(Json());
        var json = JsonSerializer.Serialize(store.Get().ToPublic(null));
        foreach (var secret in new[] { "atlassian", Email, Token }) Assert.DoesNotContain(secret, json);
    }

    // ---------------------------------------------------------------- fakes

    private static JsonObject Issue(string key, string summary, string? due) => new()
    {
        ["id"] = "10001", ["key"] = key, ["self"] = Site + "/rest/api/3/issue/10001",
        ["fields"] = new JsonObject
        {
            ["summary"] = summary, ["duedate"] = due, ["description"] = "never shown", ["assignee"] = new JsonObject { ["displayName"] = "Somebody" },
            ["status"] = new JsonObject { ["name"] = "In Progress" }, ["priority"] = new JsonObject { ["name"] = "High" },
        },
    };

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Hand-written answers in the shape Atlassian documents; nobody's real issues.</summary>
    private sealed class FakeJira : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, Uri Uri, string? Auth)> Calls = [];
        public HttpStatusCode Status = HttpStatusCode.OK;
        public HttpStatusCode TenantStatus = HttpStatusCode.OK;
        public TimeSpan? RetryAfter;
        public string TenantInfo = $$"""{"cloudId":"{{CloudId}}"}""";
        public JsonObject[][] Pages = [[Issue("AB-1", "One", "2026-12-09")]];
        public Action? OnSearch;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Calls.Add((request.Method, uri, request.Headers.Authorization?.ToString()));
            if (uri.AbsolutePath == "/_edge/tenant_info") return Answer(TenantStatus, TenantInfo);
            OnSearch?.Invoke();
            if (Status != HttpStatusCode.OK) return Answer(Status, "no");
            var at = uri.Query.Split("nextPageToken=page%3D") is [_, var n] ? int.Parse(n) : 0;
            var body = new JsonObject { ["issues"] = new JsonArray([.. Pages[at].Select(i => i.DeepClone())]) };
            if (at + 1 < Pages.Length) body["nextPageToken"] = "page=" + (at + 1);
            return Answer(HttpStatusCode.OK, body.ToJsonString());
        }

        private Task<HttpResponseMessage> Answer(HttpStatusCode status, string body)
        {
            var answer = new HttpResponseMessage(status) { Content = new StringContent(body) };
            if (status == HttpStatusCode.Redirect) answer.Headers.Location = new Uri("https://elsewhere.example.org/");
            if (RetryAfter is { } wait) answer.Headers.RetryAfter = new(wait);
            return Task.FromResult(answer);
        }
    }
}
