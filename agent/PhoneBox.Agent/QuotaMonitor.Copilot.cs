using System.Globalization;
using System.Text.Json;

namespace PhoneBox.Agent;

public sealed partial class QuotaMonitor
{
    private const string CopilotId = "copilot";
    private const string CopilotName = "Copilot";
    private const string CopilotUrl = "https://api.github.com/copilot_internal/user";
    private static readonly TimeSpan CopilotInterval = TimeSpan.FromMinutes(5);
    private static readonly (string Key, string Label)[] CopilotWindows =
        [("premium_interactions", "Premium requests"), ("chat", "Chat"), ("completions", "Completions")];

    private volatile QuotaProvider? _copilot;
    private HttpClient? _copilotHttp;
    private long? _copilotLastPoll;

    internal TimeProvider CopilotClock { get; init; } = TimeProvider.System;
    internal Func<CancellationToken, Task<string?>> ReadCopilotToken { get; init; } =
        ct => UpdateService.GhTokenAsync(ct, "github.com");

    private bool IsCopilotEnabled() => config is null || config.Get().ShowCopilotQuota();

    internal async Task CopilotTickAsync(CancellationToken ct)
    {
        // Snapshot hides the native reading while disabled. Keep it for re-enabling during the cooldown.
        if (!IsCopilotEnabled()) return;
        if (_copilotLastPoll is { } last && CopilotClock.GetElapsedTime(last) < CopilotInterval) return;

        // Turning the provider off withdraws consent for this tick: the CLI call and the request are cancelled (one already
        // received by GitHub cannot be taken back) and its answer is never cached, even if the switch is back on by then.
        using var consent = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate = new Lock();
        bool withdrawn = false, requested = false, done = false;
        QuotaProvider? result = null, previous = null, published = null;
        void OnReplaced(AgentConfig cfg)
        {
            if (cfg.ShowCopilotQuota()) return;
            lock (gate)
            {
                if (done) return; // a save that reached the listener as the tick ended; the version check below covers it
                withdrawn = true;
                // under the settings lock: CancelAsync runs the callbacks elsewhere; consent is disposed only after done
                _ = consent.CancelAsync();
            }
        }
        if (config is not null) config.Replaced += OnReplaced;
        try
        {
            if (!IsCopilotEnabled()) return; // the switch may have changed before the subscription
            var token = await ReadCopilotToken(consent.Token);
            if (!IsCopilotEnabled()) return; // the widget or switch can change while gh runs
            if (string.IsNullOrEmpty(token))
            {
                result = CopilotError("Run gh auth login to sign in to GitHub.");
                return;
            }

            // Refuse redirects, even though .NET would strip the token before following one.
            var http = _copilotHttp ??= NewHttpClient(HttpHandler ?? new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectCallback = (ctx, cancel) => ConnectIpv4First(ctx.DnsEndPoint, cancel),
            });
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(consent.Token);
            budget.CancelAfter(TimeSpan.FromSeconds(15));
            lock (gate)
            {
                if (withdrawn) return;
                requested = true;
            }
            var body = await UpdateService.GetStringAsync(http, CopilotUrl, "application/json", token, 64 * 1024, budget.Token);
            result = ParseCopilotQuota(body, CopilotClock.GetUtcNow().ToUnixTimeMilliseconds())
                ?? CopilotError("GitHub did not report usable Copilot quotas.");
        }
        catch (OperationCanceledException) when (consent.IsCancellationRequested && !ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            result = CopilotError("GitHub did not report usable Copilot quotas.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null)
        {
            result = CopilotError("GitHub refused the Copilot quota request.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            result = CopilotError("Could not reach GitHub for Copilot quotas.");
        }
        finally
        {
            // Read under the settings lock, so a save is entirely before (and reached the listener) or after (and moves it).
            var before = config?.GetLive().Version;
            lock (gate)
            {
                if (!withdrawn && result is not null)
                {
                    previous = _copilot;
                    _copilot = published = result;
                }
                // Monotonic and measured from completion: failures, clock changes and manual refreshes cannot shorten it.
                // A tick that neither sent the request nor has an answer leaves the schedule and the reading as they were.
                if (requested || result is not null) _copilotLastPoll = CopilotClock.GetTimestamp();
                done = true;
            }
            if (config is not null) config.Replaced -= OnReplaced;
            // A save from then on may have missed the listener, and a quick off and on leaves no trace but the version:
            // any save in that short window puts the earlier reading back.
            if (published is not null && config is not null && config.GetLive().Version != before)
                Interlocked.CompareExchange(ref _copilot, previous, published);
        }
    }

    private static QuotaProvider CopilotError(string error) => new(CopilotId, CopilotName, "", [], null, null, error);

    private QuotaProvider? CopilotSnapshot(QuotaProvider? external, long now)
    {
        var local = IsCopilotEnabled() ? _copilot : null;
        // Only a fresh CodexBar answer can hide a native error. An old or failed answer would hide why polling failed.
        return local is { Error: not null } && !CodexBar.IsFreshReading(external, now)
            ? local : CodexBar.Select(local, external, now);
    }

    internal static QuotaProvider? ParseCopilotQuota(string json, long now)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("quota_snapshots", out var snapshots)
            || snapshots.ValueKind != JsonValueKind.Object) return null;

        long? resetAt = null;
        if (root.TryGetProperty("quota_reset_date", out var reset) && reset.ValueKind != JsonValueKind.Null)
        {
            if (reset.ValueKind != JsonValueKind.String) return null;
            if (DateOnly.TryParseExact(reset.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                resetAt = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds();
            else if (reset.TryGetDateTimeOffset(out var timestamp))
                resetAt = timestamp.ToUnixTimeMilliseconds();
            else
                return null;
        }

        List<QuotaLimit> limits = [];
        foreach (var (key, label) in CopilotWindows)
        {
            if (!snapshots.TryGetProperty(key, out var quota)) continue;
            if (quota.ValueKind != JsonValueKind.Object) return null;
            if (quota.TryGetProperty("unlimited", out var unlimited))
            {
                if (unlimited.ValueKind == JsonValueKind.True) continue;
                if (unlimited.ValueKind != JsonValueKind.False) return null;
            }
            if (Num(quota, "entitlement") is not { } entitlement || entitlement < 0) return null;
            if (entitlement == 0) continue; // e.g. Copilot Free has no premium allowance

            double percentRemaining;
            if (quota.TryGetProperty("percent_remaining", out _))
            {
                if (Num(quota, "percent_remaining") is not { } pct) return null;
                percentRemaining = Math.Clamp(pct, 0, 100);
            }
            else
            {
                if (Num(quota, "remaining") is not { } remaining) return null;
                percentRemaining = 100 * (Math.Clamp(remaining, 0, entitlement) / entitlement);
            }
            limits.Add(new QuotaLimit(label, 100 - percentRemaining, resetAt, null, "normal"));
        }
        return limits.Count == 0 ? null : new(CopilotId, CopilotName, "", limits, null, now, null);
    }
}
