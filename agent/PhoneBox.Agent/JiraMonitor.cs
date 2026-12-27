using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>
/// An issue as the phone gets it: its key, summary, status and priority names and due date ("2026-12-31", null without one).
/// Never its description, comments, people or address.
/// </summary>
public sealed record JiraIssue(string Key, string Summary, string? Status, string? Priority, string? Due);

/// <summary>
/// Connected: the last reading worked. ErrorKind: "setup" (something is missing in Settings), "refused" (Jira refused the
/// token) or "failed" (no usable answer; the agent tries again), else null. Updated: when the issues were read (ms).
/// </summary>
public sealed record JiraSnapshot(bool Connected, string? ErrorKind, long? Updated, IReadOnlyList<JiraIssue> Issues);

/// <summary>What one Task board gets; canOpen is that widget's own option. List: which account's issues these are, a random id that a tap sends back.</summary>
public sealed record JiraBoard(bool Enabled, bool CanOpen, JiraSnapshot Snapshot, string? List = null);

/// <summary>
/// Reads the Jira Cloud issues that are assigned to the user and not done, for the Task board widgets whose source is Jira:
/// only while Jira is on in Settings and such a widget is on an enabled page, every <see cref="PollEvery"/>, one reading
/// however many phones ask. GET requests with one fixed query. Everything stays in memory; a phone request only reads the
/// last snapshot. After Jira refuses the token nothing is sent until the site, the email or the token changes.
/// </summary>
public sealed partial class JiraMonitor : BackgroundService
{
    internal const string Source = "jira";
    internal const string Gateway = "https://api.atlassian.com/ex/jira/";
    internal const string Query = "assignee = currentUser() AND statusCategory != Done ORDER BY duedate ASC, priority DESC";
    internal const int MaxIssues = 200;
    internal const int PageSize = 100;
    /// <summary>Jira may put fewer issues on a page than asked for: the requests of one reading are limited as well.</summary>
    internal const int MaxPages = 5;
    internal static readonly TimeSpan PollEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(1);

    private sealed record Published(JiraSnapshot Value, string? Account, string? List = null);

    private readonly ConfigStore _config;
    private readonly ILogger<JiraMonitor> _log;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private volatile Published _published = new(Empty(null), null);
    private string? _account;
    private string? _list; // a new one for each site and account, so a tap on an older list opens nothing
    private string? _refused; // the account Jira refused: it stays refused when Jira is turned off and on
    private string? _cloudId;
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;
    private int _failures;

    /// <summary>Test seam: opens an issue's page on this computer.</summary>
    internal Action<Uri> Opener { get; init; } = FeedMonitor.OpenInBrowser;

    public JiraMonitor(ConfigStore config, ILogger<JiraMonitor> log)
        : this(config, log, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, TimeProvider.System) { }

    /// <summary>No redirects: the token goes to the address below and nowhere else.</summary>
    internal JiraMonitor(ConfigStore config, ILogger<JiraMonitor> log, HttpMessageHandler handler, TimeProvider time)
    {
        _config = config;
        _log = log;
        _time = time;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PhoneBox/" + AppPaths.Version);
    }

    internal static JiraSnapshot Empty(string? errorKind) => new(false, errorKind, null, []);

    private static bool IsJira(WidgetConfig w) => w.Str("source") == Source;

    internal static bool Wanted(AgentConfig c) => PanelWidgets.OnEnabledPages(c, TrelloMonitor.WidgetType).Any(IsJira);

    private static string AccountOf(AgentConfig c) => string.Join('\n', c.Jira.Site, c.Jira.Email, c.Jira.Token, c.Jira.Scoped);

    private static bool IsActive(AgentConfig c, string account) => c.Jira.Enabled && Wanted(c) && AccountOf(c) == account;

    /// <summary>The last answer for the Task board this phone names as "page/widget", null when it is not one with Jira; never asks Jira.</summary>
    public JiraBoard? Board(string? deviceId, string? widget) => Board(_config.Get(), deviceId, widget);

    private JiraBoard? Board(AgentConfig c, string? deviceId, string? widget)
    {
        if (PanelWidgets.Find(c, deviceId, widget, TrelloMonitor.WidgetType) is not { } w || !IsJira(w)) return null;
        var published = _published;
        var current = c.Jira.Enabled && published.Account == AccountOf(c);
        return new(c.Jira.Enabled, w.Bool("openIssue") == true, current ? published.Value : Empty(null), current ? published.List : null);
    }

    /// <summary>
    /// Opens an issue of the current list in this computer's browser, for a widget with its own option on. The address is made
    /// here from the site in Settings and the key Jira gave. False when it is not allowed, not in the list, tapped on a list of another site or did not work.
    /// </summary>
    public bool Open(string? deviceId, string? widget, string? key, string? list)
    {
        var c = _config.Get(); // one read: the list and the site belong together
        if (Board(c, deviceId, widget) is not { Enabled: true, CanOpen: true, List: { } current } board || current != list
            || board.Snapshot.Issues.All(i => i.Key != key) || c.Jira.Site is not { } site) return false;
        try { Opener(new Uri(site + "/browse/" + key)); }
        catch (Exception ex) { _log.LogWarning("jira: could not open an issue: {Msg}", ex.GetType().Name); return false; }
        _log.LogInformation("jira issue opened from the phone");
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Tick(ct);
            try { await Task.Delay(TimeSpan.FromSeconds(5), _time, ct); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One turn of the loop: start, stop or switch account, and read when a reading is due.</summary>
    internal async Task Tick(CancellationToken ct)
    {
        var c = _config.Get();
        if (!c.Jira.Enabled || !Wanted(c))
        {
            Reset(null);
            return;
        }
        var account = AccountOf(c);
        if (account != _account) Reset(account);
        if (c.Jira.Site is not { } site || !JiraConfig.ValidEmail(c.Jira.Email) || !JiraConfig.ValidToken(c.Jira.Token))
        {
            _published = new(Empty("setup"), account);
            return;
        }
        if (_refused == account)
        {
            _published = new(Empty("refused"), account);
            return;
        }
        if (_time.GetUtcNow() < _nextPoll) return;
        TimeSpan? retryAfter = null;
        try
        {
            var login = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(c.Jira.Email + ":" + c.Jira.Token)));
            // null: turned off, the widget removed or another account while it read: the next turn starts over
            if (await Read(site, c.Jira.Scoped, login, account, ct) is not { } issues || !IsActive(_config.Get(), account)) return;
            var end = _time.GetUtcNow();
            _published = new(new(true, null, end.ToUnixTimeMilliseconds(), issues), account, _list);
            _failures = 0;
            _nextPoll = end + PollEvery;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var answer = ex as JiraAnswerException;
            // only a request with the token can have it refused
            var refused = answer is { WithToken: true, Status: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };
            // it counts even when Jira was turned off meanwhile: turning it on again must not send that token again
            // and its issues are gone for whoever turns it on before the next turn
            if (refused) (_refused, _published) = (account, new(Empty("refused"), account));
            if (!IsActive(_config.Get(), account)) return;
            retryAfter = answer?.RetryAfter;
            _failures++;
            _nextPoll = _time.GetUtcNow() + RetryDelay(_failures, retryAfter);
            // a refusal takes the issues off the phone; after any other failure the last ones stay, marked as not current
            _published = new(refused ? Empty("refused") : _published.Value with { Connected = false, ErrorKind = "failed" }, account, _list);
            // never the site, the email, the token or an issue
            _log.LogInformation("jira: {Msg}", answer is null ? ex.GetType().Name : "HTTP " + (int)answer.Status);
        }
    }

    /// <summary>1 minute, then 2, 4, 8 and 15; all of the wait Jira asks for when that is longer, up to a day.</summary>
    internal static TimeSpan RetryDelay(int failures, TimeSpan? asked)
    {
        var own = SteamMonitor.RateLimitDelay(failures, null);
        return asked is { } wait && wait > own ? (wait < LongestWait ? wait : LongestWait) : own;
    }

    private void Reset(string? account)
    {
        if (account != _account) _list = Guid.NewGuid().ToString("N");
        _account = account;
        _cloudId = null;
        _failures = 0;
        _nextPoll = DateTimeOffset.MinValue;
        _published = new(Empty(null), account);
    }

    private async Task<List<JiraIssue>?> Read(string site, bool scoped, AuthenticationHeaderValue login, string account, CancellationToken ct)
    {
        var api = site;
        if (scoped)
        {
            // the site's id, which its public address gives without a login
            _cloudId ??= Guid.TryParse(Text((await Get(site + "/_edge/tenant_info", null, ct))?["cloudId"]), out var id) ? id.ToString() : throw new InvalidDataException();
            api = Gateway + _cloudId;
        }
        var issues = new Dictionary<string, JiraIssue>(StringComparer.Ordinal);
        string? next = null;
        for (var page = 0; page < MaxPages && issues.Count < MaxIssues; page++)
        {
            // checked before each request with the token: once Jira is turned off, nothing more is asked
            if (!IsActive(_config.Get(), account)) return null;
            var answer = await Get($"{api}/rest/api/3/search/jql?jql={Uri.EscapeDataString(Query)}&fields=summary,status,priority,duedate&maxResults={PageSize}"
                + (next is null ? "" : "&nextPageToken=" + Uri.EscapeDataString(next)), login, ct);
            if (answer?["issues"] is not JsonArray list) throw new InvalidDataException();
            foreach (var issue in list.OfType<JsonObject>().Select(Issue))
                if (issue is not null && issues.Count < MaxIssues) issues.TryAdd(issue.Key, issue);
            var token = Text(answer["nextPageToken"]);
            if (string.IsNullOrEmpty(token) || token == next) break;
            next = token;
        }
        // soonest due first and issues without a date last; ties keep Jira's order, which is by priority
        return issues.Values.OrderBy(i => i.Due ?? "9999-99-99", StringComparer.Ordinal).ToList();
    }

    [GeneratedRegex("^[A-Z][A-Z0-9_]{0,99}-[0-9]{1,18}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyShape();

    internal static JiraIssue? Issue(JsonObject issue)
    {
        if (Text(issue["key"]) is not { } key || !KeyShape().IsMatch(key) || issue["fields"] is not JsonObject fields) return null;
        var due = DateOnly.TryParseExact(Text(fields["duedate"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        return new(key, TrelloMonitor.Clean(Text(fields["summary"])) ?? "…", Name(fields["status"]), Name(fields["priority"]), due);
    }

    private static string? Name(JsonNode? value) => value is JsonObject o ? TrelloMonitor.Clean(Text(o["name"])) : null;

    private async Task<JsonObject?> Get(string address, AuthenticationHeaderValue? login, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = login;
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var wait = response.Headers.RetryAfter;
            throw new JiraAnswerException(response.StatusCode, wait?.Delta ?? wait?.Date - _time.GetUtcNow(), login is not null);
        }
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject;
    }

    private static string? Text(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

internal sealed class JiraAnswerException(HttpStatusCode status, TimeSpan? retryAfter, bool withToken) : Exception
{
    public HttpStatusCode Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool WithToken { get; } = withToken;
}
