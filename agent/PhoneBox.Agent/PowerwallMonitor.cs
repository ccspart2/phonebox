using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PhoneBox.Agent;

/// <summary>Settings › General › Tesla Powerwall: the Backup Gateway on the home network.</summary>
public sealed class PowerwallConfig
{
    /// <summary>The gateway's address on the home network ("192.168.1.50" or "https://…"); empty = off.</summary>
    public string? Host { get; set; }

    /// <summary>
    /// The gateway's customer password: by default the last 5 characters of the password on the sticker inside the
    /// gateway's door. Settings may write it but never read it ("passwordSet" instead), and it is never logged.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>The settings page's copy: "passwordSet" instead of the password, as for the Ollama key.</summary>
    internal static void Redact(JsonObject config)
    {
        if (config["powerwall"] is not JsonObject pw) return;
        var set = pw["password"] is JsonValue v && v.TryGetValue<string>(out var p) && p.Length > 0;
        pw.Remove("password");
        pw["passwordSet"] = set;
    }

    /// <summary>A save without a password (the page never had it) keeps the stored one; "" clears it.</summary>
    internal static bool KeepPassword(AgentConfig? proposed, PowerwallConfig stored)
    {
        if (proposed?.Powerwall is not { Password: null } pw || stored.Password is null) return false;
        pw.Password = stored.Password;
        return true;
    }
}

/// <summary>The gateway's lifetime energy counters, in Wh.</summary>
public sealed record EnergyCounters(double Solar, double Home, double Import, double Export, double Charge, double Discharge)
{
    public EnergyCounters Minus(EnergyCounters b) => new(
        Math.Max(0, Solar - b.Solar), Math.Max(0, Home - b.Home), Math.Max(0, Import - b.Import),
        Math.Max(0, Export - b.Export), Math.Max(0, Charge - b.Charge), Math.Max(0, Discharge - b.Discharge));
}

/// <summary>
/// One reading of the house: live power in W (solar produced, home used, the Powerwalls' charge (negative) or discharge
/// (positive), the grid's import (positive) or export (negative)), the Powerwalls' state, the grid's state and the day's
/// energy so far. Only these numbers reach the phone: never the site's name, the gateway's serial or the password.
/// </summary>
public sealed record EnergySnapshot(
    bool Connected, string? Error, long At,
    double SolarW, double HomeW, double BatteryW, double GridW,
    double? BatteryPct, double? CapacityWh, double? RemainingWh, int? Batteries, double? ReservePct, string? Mode,
    string Grid, long? OutageSince,
    long? TodaySince, EnergyCounters? Today);

/// <summary>
/// Reads a Tesla Backup Gateway 2 (Powerwall 2 / Powerwall+) over its local API: live power from /api/meters/aggregates,
/// the charge from /api/system_status/soe, the grid from /api/system_status/grid_status, and once a minute the capacity
/// from /api/system_status and the reserve and mode from /api/operation. The day's totals are the lifetime counters
/// minus their value at local midnight, kept in powerwall-day.json. Runs only while Settings › General › Tesla Powerwall
/// has an address; every 5 s while an energy widget is on a page, otherwise once a minute so midnight is never missed.
/// </summary>
public sealed class PowerwallMonitor(ConfigStore config, ILogger<PowerwallMonitor> log) : BackgroundService
{
    internal PowerwallMonitor(ILogger<PowerwallMonitor> log) : this(null!, log) { }

    internal static readonly string[] WidgetTypes = ["energy-flow", "energy-today", "powerwall"];
    internal static readonly TimeSpan FastPoll = TimeSpan.FromSeconds(5);
    /// <summary>After a failed or skipped reading, the next try (while a widget shows the figures): the gateway's
    /// hiccups come and go within seconds, and one request every 2 s is still light for it.</summary>
    internal static readonly TimeSpan QuickRetry = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan SlowPoll = TimeSpan.FromMinutes(1);
    /// <summary>After the gateway refuses the password, the wait before trying again: it locks out repeated failures.</summary>
    internal static readonly TimeSpan LoginBackoff = TimeSpan.FromMinutes(5);
    /// <summary>The last reading before midnight counts as the day's start if it is no older than this.</summary>
    internal static readonly TimeSpan CarryOver = TimeSpan.FromHours(12);

    /// <summary>For tests: the gateway address and password, overriding the setting.</summary>
    internal (string Host, string Password)? Override { get; set; }
    /// <summary>For tests: a fake handler instead of the network.</summary>
    internal HttpMessageHandler? HttpHandler { get; init; }
    /// <summary>For tests: the clock; local time decides the day.</summary>
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    internal string StatePath { get; init; } = Path.Combine(AppPaths.LocalDir, "powerwall-day.json");

    private volatile EnergySnapshot? _snapshot;
    private HttpClient? _http;
    private (string Host, string Password)? _target;
    private bool _signedIn;
    private DateTimeOffset _loginBlockedUntil;
    private string? _loginError;
    private int _poll;
    private DateTimeOffset _goodAt; // the last reading that made sense
    private int _zeroCharge; // readings in a row that said 0 %
    private bool _retrySoon; // the last reading failed or was skipped: try again after QuickRetry
    internal bool RetrySoon => _retrySoon;
    /// <summary>
    /// How long a gateway that answers 502 or with an empty reading keeps its last good one on the widgets: the Backup
    /// Gateway does that now and then (more so while the Tesla app is reading it), and a blink to "offline" helps no one.
    /// </summary>
    internal static readonly TimeSpan KeepLastGood = TimeSpan.FromMinutes(1);
    private JsonElement? _systemStatus, _operation;
    private DayState? _day;
    private bool _dayLoaded;
    private DateTimeOffset _savedAt;
    private long? _outageSince;

    public bool Configured => Target() is not null;

    /// <summary>What /api/energy sends.</summary>
    public object View()
    {
        if (!Configured) return new { configured = false };
        var s = _snapshot;
        if (s is null) return new { configured = true, connected = false, error = _loginError };
        return new
        {
            configured = true, connected = s.Connected, error = s.Error, at = s.At,
            solarW = s.SolarW, homeW = s.HomeW, batteryW = s.BatteryW, gridW = s.GridW,
            batteryPct = s.BatteryPct, capacityWh = s.CapacityWh, remainingWh = s.RemainingWh, batteries = s.Batteries,
            reservePct = s.ReservePct, mode = s.Mode, grid = s.Grid, outageSince = s.OutageSince,
            today = s.Today is { } t ? new
            {
                since = s.TodaySince, solarWh = t.Solar, homeWh = t.Home, importWh = t.Import, exportWh = t.Export,
                chargeWh = t.Charge, dischargeWh = t.Discharge,
            } : null,
        };
    }

    private (string Host, string Password)? Target()
    {
        if (Override is { } o) return o;
        var pw = config?.Get().Powerwall;
        return pw is { Host: { Length: > 0 } host, Password: { Length: > 0 } password } && !string.IsNullOrWhiteSpace(host)
            ? (host.Trim(), password) : null;
    }

    private bool WidgetShown() =>
        config is null || config.Get().Widgets(enabledPagesOnly: true).Any(w => WidgetTypes.Contains(w.Type));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await PollAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { log.LogDebug("powerwall: {Msg}", ex.Message); }
            try { await Task.Delay(!Configured || !WidgetShown() ? SlowPoll : _retrySoon ? QuickRetry : FastPoll, ct); }
            catch (OperationCanceledException) { break; }
        }
        SaveDay();
    }

    /// <summary>One reading; the snapshot afterwards says what happened.</summary>
    internal async Task PollAsync(CancellationToken ct)
    {
        var target = Target();
        if (target is null) { _snapshot = null; _target = null; return; }
        if (_target != target)
        {
            // a new address or password: a new session, and a refused password may be tried at once
            _target = target; _signedIn = false; _loginBlockedUntil = default; _loginError = null;
            _http?.Dispose(); _http = null; _systemStatus = _operation = null;
        }
        var now = Now();
        if (!_signedIn)
        {
            if (now < _loginBlockedUntil) return;
            if (!await LoginAsync(target.Value, ct)) { _loginBlockedUntil = now + LoginBackoff; Offline(_loginError!); return; }
        }
        try
        {
            var aggregates = await GetAsync("meters/aggregates", ct);
            if (aggregates is null) return; // signed out: the next poll signs in again
            // a reply with every lifetime counter at zero is the gateway between two states, not the house: taken as
            // real, it would show 0 kW everywhere and, at midnight, start the day's totals from nothing
            if (!Plausible(aggregates.Value)) { Glitch("The gateway sent an empty reading."); return; }
            var soe = await GetAsync("system_status/soe", ct);
            var grid = await GetAsync("system_status/grid_status", ct);
            if (_poll++ % 12 == 0 || _systemStatus is null)
            {
                // the same goes for the capacity: an empty reply keeps the last one
                var status = await GetAsync("system_status", ct);
                if (Num(status, "nominal_full_pack_energy") is > 0) _systemStatus = status;
                _operation = await GetAsync("operation", ct) ?? _operation;
            }
            // 0 % is believed only when the gateway says it three times in a row
            var charge = Num(soe, "percentage");
            _zeroCharge = charge is 0 ? _zeroCharge + 1 : 0;
            if (charge is 0 && _zeroCharge < 3 && _snapshot?.BatteryPct is > 0) soe = null;
            var reading = Read(aggregates.Value, soe, grid, _systemStatus, _operation, now);
            if (reading.BatteryPct is null && _snapshot?.BatteryPct is { } kept) reading = reading with { BatteryPct = kept };
            _snapshot = reading;
            _goodAt = now;
            _retrySoon = false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            Glitch("The gateway did not answer: " + ex.Message);
        }
    }

    /// <summary>
    /// A reading whose lifetime counters are all there and not all zero, and whose grid and home meters have reported:
    /// between two states the gateway answers with every power at 0 and a last report from the year 0001.
    /// </summary>
    internal static bool Plausible(JsonElement aggregates)
    {
        double total = 0;
        foreach (var meter in new[] { "site", "load", "solar", "battery" })
        {
            if (Meter(aggregates, meter, "energy_imported") is not { } imported || Meter(aggregates, meter, "energy_exported") is not { } exported) return false;
            total += imported + exported;
        }
        foreach (var meter in new[] { "site", "load" })
            if (aggregates.TryGetProperty(meter, out var m) && Str(m, "last_communication_time") is { } seen && seen.StartsWith("0001-", StringComparison.Ordinal)) return false;
        return total > 0;
    }

    /// <summary>A failed or empty reading: the last good one stays for <see cref="KeepLastGood"/>, then the widgets say so.</summary>
    private void Glitch(string error)
    {
        _retrySoon = true;
        if (_snapshot is { Connected: true } && Now() - _goodAt < KeepLastGood) return;
        Offline(error);
    }

    private void Offline(string error)
    {
        var s = _snapshot;
        _snapshot = s is null
            ? new EnergySnapshot(false, error, Now().ToUnixTimeMilliseconds(), 0, 0, 0, 0, null, null, null, null, null, null, "unknown", null, null, null)
            : s with { Connected = false, Error = error };
    }

    private HttpClient Http(string host)
    {
        if (_http is not null) return _http;
        var handler = HttpHandler ?? new SocketsHttpHandler
        {
            CookieContainer = new CookieContainer(),
            UseCookies = true,
            // the gateway's certificate is self-signed for its own name; it is only ever reached on the home network
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        };
        var baseUrl = host.Contains("://", StringComparison.Ordinal) ? host.TrimEnd('/') : "https://" + host.TrimEnd('/');
        _http = new HttpClient(handler, disposeHandler: HttpHandler is null) { BaseAddress = new Uri(baseUrl + "/api/"), Timeout = TimeSpan.FromSeconds(10) };
        return _http;
    }

    private async Task<bool> LoginAsync((string Host, string Password) target, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new
        {
            username = "customer", password = target.Password, email = "phonebox@localhost",
            clientInfo = new { timezone = TimeZoneInfo.Local.Id },
        });
        try
        {
            using var r = await Http(target.Host).PostAsync("login/Basic", new StringContent(body, Encoding.UTF8, "application/json"), ct);
            if (r.IsSuccessStatusCode) { _signedIn = true; _loginError = null; return true; }
            _loginError = r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest
                ? "The gateway refused the password. It is the last 5 characters of the password on the sticker inside the gateway's door, unless you set your own."
                : r.StatusCode == HttpStatusCode.TooManyRequests
                    ? "The gateway is refusing sign-ins for a while after too many attempts."
                    : $"The gateway's sign-in answered {(int)r.StatusCode}.";
            log.LogInformation("powerwall: sign-in refused ({Status})", (int)r.StatusCode);
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _loginError = "The gateway did not answer: " + ex.Message;
            return false;
        }
    }

    private async Task<JsonElement?> GetAsync(string path, CancellationToken ct)
    {
        using var r = await Http(_target!.Value.Host).GetAsync(path, ct);
        if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { _signedIn = false; return null; }
        r.EnsureSuccessStatusCode();
        var bytes = await r.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > 1024 * 1024) throw new JsonException("reply too large");
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }

    /// <summary>The gateway's raw charge has its own 5 % floor; the Tesla app shows it scaled to 0-100.</summary>
    internal static double AppPercent(double raw) => Math.Round(Math.Clamp((raw - 5) / 0.95, 0, 100), 1);

    internal EnergySnapshot Read(JsonElement aggregates, JsonElement? soe, JsonElement? grid, JsonElement? status, JsonElement? operation, DateTimeOffset now)
    {
        double Power(string meter) => Meter(aggregates, meter, "instant_power") ?? 0;
        var counters = new EnergyCounters(
            Meter(aggregates, "solar", "energy_exported") ?? 0, Meter(aggregates, "load", "energy_imported") ?? 0,
            Meter(aggregates, "site", "energy_imported") ?? 0, Meter(aggregates, "site", "energy_exported") ?? 0,
            Meter(aggregates, "battery", "energy_imported") ?? 0, Meter(aggregates, "battery", "energy_exported") ?? 0);

        var gridState = Str(grid, "grid_status") switch
        {
            "SystemGridConnected" => "connected",
            "SystemIslandedActive" or "SystemIslandedReady" => "outage",
            "SystemTransitionToGrid" or "SystemTransitionToIsland" or "SystemMicroGridFaulted" => "transition",
            _ => "unknown",
        };
        if (gridState == "outage") _outageSince ??= now.ToUnixTimeMilliseconds();
        else if (gridState == "connected") _outageSince = null;

        int? blocks = status is { ValueKind: JsonValueKind.Object } st && st.TryGetProperty("battery_blocks", out var b) && b.ValueKind == JsonValueKind.Array
            ? b.GetArrayLength() : (int?)Num(status, "available_blocks");
        var (since, today) = Today(counters, now);
        return new EnergySnapshot(true, null, now.ToUnixTimeMilliseconds(),
            Math.Max(0, Power("solar")), Math.Max(0, Power("load")), Power("battery"), Power("site"),
            Num(soe, "percentage") is { } pct ? AppPercent(pct) : null,
            Num(status, "nominal_full_pack_energy"), Num(status, "nominal_energy_remaining"), blocks is > 0 ? blocks : null,
            Num(operation, "backup_reserve_percent") is { } reserve ? AppPercent(reserve) : null, Str(operation, "real_mode"),
            gridState, _outageSince, since, today);
    }

    // ---------------------------------------------------------------- the day's totals

    private sealed record DayState(string Day, EnergyCounters Start, long StartAt, EnergyCounters Last, long LastAt);

    /// <summary>
    /// The energy since the day began: the counters now minus those at its start. The start is the last reading before
    /// midnight when there is a recent one (a Mac asleep overnight then misses nothing from the morning), else the
    /// day's first reading, whose time the widget then shows ("since 7:12 am").
    /// </summary>
    internal (long Since, EnergyCounters Today) Today(EnergyCounters now, DateTimeOffset at)
    {
        var day = at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var ms = at.ToUnixTimeMilliseconds();
        if (!_dayLoaded) { _day = LoadDay(); _dayLoaded = true; } // what the agent knew before it last stopped
        if (_day is null || _day.Day != day)
        {
            var previous = _day;
            var carry = previous is not null && string.CompareOrdinal(previous.Day, day) < 0 && ms - previous.LastAt <= CarryOver.TotalMilliseconds
                && previous.LastAt <= ms;
            _day = carry ? new DayState(day, previous!.Last, previous.LastAt, now, ms) : new DayState(day, now, ms, now, ms);
            SaveDay();
        }
        else _day = _day with { Last = now, LastAt = ms };
        if (at - _savedAt > TimeSpan.FromMinutes(5)) SaveDay();
        var midnight = new DateTimeOffset(at.Date, at.Offset).ToUnixTimeMilliseconds();
        return (Math.Max(_day.StartAt, midnight), now.Minus(_day.Start));
    }

    private DayState? LoadDay()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<DayState>(File.ReadAllText(StatePath)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void SaveDay()
    {
        if (_day is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            var tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_day));
            File.Move(tmp, StatePath, overwrite: true);
            _savedAt = Now();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogDebug("powerwall: {Msg}", ex.Message); }
    }

    // ---------------------------------------------------------------- JSON helpers

    private static double? Meter(JsonElement aggregates, string meter, string key) =>
        aggregates.ValueKind == JsonValueKind.Object && aggregates.TryGetProperty(meter, out var m) ? Num(m, key) : null;

    private static double? Num(JsonElement? e, string key) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static string? Str(JsonElement? e, string key) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public override void Dispose()
    {
        _http?.Dispose();
        base.Dispose();
    }
}
