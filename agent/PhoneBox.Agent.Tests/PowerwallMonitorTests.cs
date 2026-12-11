using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Tesla Powerwall widgets' data: a Backup Gateway's local API, read by PowerwallMonitor.</summary>
public sealed class PowerwallMonitorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pb-powerwall-" + Guid.NewGuid());
    private DateTimeOffset _now = new(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(-4));
    private readonly Gateway _gw = new();

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private PowerwallMonitor Monitor(string password = "QWXYZ") => new(NullLogger<PowerwallMonitor>.Instance)
    {
        Override = ("192.168.1.50", password),
        HttpHandler = _gw,
        Now = () => _now,
        StatePath = Path.Combine(_dir, "powerwall-day.json"),
    };

    private static JsonElement View(PowerwallMonitor m) => JsonSerializer.SerializeToElement(m.View());

    [Fact]
    public async Task ReadsLivePowerThePowerwallsAndTheGrid()
    {
        var m = Monitor();
        await m.PollAsync(default);
        var v = View(m);
        Assert.True(v.GetProperty("connected").GetBoolean());
        Assert.Equal(6400, v.GetProperty("solarW").GetDouble());
        Assert.Equal(1900, v.GetProperty("homeW").GetDouble());
        Assert.Equal(-2300, v.GetProperty("batteryW").GetDouble()); // charging
        Assert.Equal(-2200, v.GetProperty("gridW").GetDouble()); // exporting
        Assert.Equal(80.4, v.GetProperty("batteryPct").GetDouble()); // the gateway's 81.4 as the Tesla app shows it
        Assert.Equal(100, v.GetProperty("reservePct").GetDouble());
        Assert.Equal("self_consumption", v.GetProperty("mode").GetString());
        Assert.Equal(3, v.GetProperty("batteries").GetInt32());
        Assert.Equal(42625, v.GetProperty("capacityWh").GetDouble());
        Assert.Equal("connected", v.GetProperty("grid").GetString());
        // only numbers: nothing that names the site, the gateway or the password
        var json = v.GetRawText();
        Assert.DoesNotContain("Example Home", json);
        Assert.DoesNotContain("QWXYZ", json);
        Assert.DoesNotContain("1232100", json);
    }

    [Fact]
    public async Task ARefusedPasswordWaitsBeforeTryingAgain()
    {
        var m = Monitor("wrong");
        await m.PollAsync(default);
        Assert.Equal(1, _gw.Logins);
        var v = View(m);
        Assert.False(v.GetProperty("connected").GetBoolean());
        Assert.Contains("refused the password", v.GetProperty("error").GetString());

        await m.PollAsync(default); // within the wait: the gateway is not asked again, it locks out repeated failures
        Assert.Equal(1, _gw.Logins);
        _now += PowerwallMonitor.LoginBackoff;
        await m.PollAsync(default);
        Assert.Equal(2, _gw.Logins);
    }

    [Fact]
    public async Task AnEmptyReadingOrA502KeepsTheLastGoodOneForAMinute()
    {
        var m = Monitor();
        await m.PollAsync(default);
        var before = View(m).GetProperty("today").GetProperty("homeWh").GetDouble();

        Assert.False(m.RetrySoon);
        _gw.Empty = true;
        _now += TimeSpan.FromSeconds(5);
        await m.PollAsync(default);
        Assert.True(m.RetrySoon); // the next try comes after 2 s, not 5
        var v = View(m);
        Assert.True(v.GetProperty("connected").GetBoolean()); // not 0 kW everywhere
        Assert.Equal(6400, v.GetProperty("solarW").GetDouble());
        Assert.Equal(before, v.GetProperty("today").GetProperty("homeWh").GetDouble()); // the day's totals untouched

        _gw.Empty = false; _gw.NotReady = true; // counters there, but no meter has reported: the same
        _now += TimeSpan.FromSeconds(5);
        await m.PollAsync(default);
        Assert.Equal(1900, View(m).GetProperty("homeW").GetDouble());

        _gw.NotReady = false; _gw.BadGateway = true;
        _now += TimeSpan.FromSeconds(30);
        await m.PollAsync(default);
        Assert.True(View(m).GetProperty("connected").GetBoolean());

        _now += PowerwallMonitor.KeepLastGood; // still failing a minute after the last good reading: now the widgets say so
        await m.PollAsync(default);
        v = View(m);
        Assert.False(v.GetProperty("connected").GetBoolean());
        Assert.Contains("502", v.GetProperty("error").GetString());

        _gw.BadGateway = false;
        await m.PollAsync(default);
        Assert.True(View(m).GetProperty("connected").GetBoolean());
        Assert.False(m.RetrySoon);
    }

    [Fact]
    public async Task ASuddenZeroChargeIsBelievedOnlyWhenRepeated()
    {
        var m = Monitor();
        await m.PollAsync(default);
        _gw.Charge = 0;
        await m.PollAsync(default);
        await m.PollAsync(default);
        Assert.Equal(80.4, View(m).GetProperty("batteryPct").GetDouble());
        await m.PollAsync(default); // the third time in a row
        Assert.Equal(0, View(m).GetProperty("batteryPct").GetDouble());
    }

    [Fact]
    public async Task AnExpiredSessionSignsInAgain()
    {
        var m = Monitor();
        await m.PollAsync(default);
        Assert.Equal(1, _gw.Logins);
        _gw.SignedIn = false; // the gateway dropped the session
        await m.PollAsync(default); // answered 401: signed out
        await m.PollAsync(default); // signs in again and reads
        Assert.Equal(2, _gw.Logins);
        Assert.True(View(m).GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task AnOutageIsShownWithItsStart()
    {
        var m = Monitor();
        _gw.GridStatus = "SystemIslandedActive";
        await m.PollAsync(default);
        var start = _now.ToUnixTimeMilliseconds();
        _now += TimeSpan.FromMinutes(5);
        await m.PollAsync(default);
        var v = View(m);
        Assert.Equal("outage", v.GetProperty("grid").GetString());
        Assert.Equal(start, v.GetProperty("outageSince").GetInt64()); // when it began, not the latest reading

        _gw.GridStatus = "SystemGridConnected";
        await m.PollAsync(default);
        v = View(m);
        Assert.Equal("connected", v.GetProperty("grid").GetString());
        Assert.Equal(JsonValueKind.Null, v.GetProperty("outageSince").ValueKind);
    }

    [Fact]
    public async Task TheDaysTotalsAreTheCountersSinceMidnight()
    {
        var m = Monitor();
        await m.PollAsync(default); // 10:00, the first reading ever: the day counts from here
        var today = View(m).GetProperty("today");
        Assert.Equal(_now.ToUnixTimeMilliseconds(), today.GetProperty("since").GetInt64());
        Assert.Equal(0, today.GetProperty("solarWh").GetDouble());

        _gw.Add(solar: 5000, home: 2000, import: 300, export: 1500, charge: 1200, discharge: 0);
        _now = _now.AddHours(13).AddMinutes(59); // 23:59
        await m.PollAsync(default);
        today = View(m).GetProperty("today");
        Assert.Equal(5000, today.GetProperty("solarWh").GetDouble());
        Assert.Equal(300, today.GetProperty("importWh").GetDouble());

        // past midnight: the new day starts from the last reading before it, so nothing after 23:59 is lost
        _gw.Add(solar: 0, home: 400, import: 400, export: 0, charge: 0, discharge: 0);
        _now = _now.AddHours(7); // 06:59 the next day, the Mac asleep in between
        await m.PollAsync(default);
        today = View(m).GetProperty("today");
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.FromHours(-4)).ToUnixTimeMilliseconds(), today.GetProperty("since").GetInt64());
        Assert.Equal(400, today.GetProperty("homeWh").GetDouble());
        Assert.Equal(0, today.GetProperty("solarWh").GetDouble());

        // the state survives a restart of the agent
        _gw.Add(solar: 800, home: 100, import: 0, export: 600, charge: 100, discharge: 0);
        _now = _now.AddHours(1);
        var again = Monitor();
        await again.PollAsync(default);
        today = View(again).GetProperty("today");
        Assert.Equal(500, today.GetProperty("homeWh").GetDouble());
        Assert.Equal(800, today.GetProperty("solarWh").GetDouble());
    }

    [Fact]
    public async Task ALongGapStartsTheDayAtTheFirstReading()
    {
        var m = Monitor();
        await m.PollAsync(default);
        _gw.Add(solar: 3000, home: 3000, import: 3000, export: 0, charge: 0, discharge: 0);
        _now = _now.AddDays(2); // the last reading is far older than the carry-over allows
        await m.PollAsync(default);
        var today = View(m).GetProperty("today");
        Assert.Equal(_now.ToUnixTimeMilliseconds(), today.GetProperty("since").GetInt64());
        Assert.Equal(0, today.GetProperty("homeWh").GetDouble());
    }

    [Fact]
    public void WithoutAGatewayTheWidgetsAreToldItIsNotSetUp()
    {
        var m = new PowerwallMonitor(NullLogger<PowerwallMonitor>.Instance) { StatePath = Path.Combine(_dir, "x.json") };
        Assert.False(View(m).GetProperty("configured").GetBoolean());
    }

    [Fact]
    public void ThePhoneMayAskForTheFigures() => Assert.True(Lan.AllowedOverLan(new Microsoft.AspNetCore.Http.PathString("/api/energy")));

    [Theory]
    [InlineData(100, 100)]
    [InlineData(5, 0)]
    [InlineData(0, 0)]
    [InlineData(52.5, 50)]
    public void TheChargeIsScaledAsTheTeslaAppShowsIt(double raw, double app) => Assert.Equal(app, PowerwallMonitor.AppPercent(raw));

    [Fact]
    public void ThePasswordNeverReachesTheSettingsPageAndASaveWithoutItKeepsIt()
    {
        var page = JsonNode.Parse("""{"powerwall":{"host":"192.168.1.50","password":"QWXYZ"}}""")!.AsObject();
        PowerwallConfig.Redact(page);
        Assert.Null(page["powerwall"]!["password"]);
        Assert.True(page["powerwall"]!["passwordSet"]!.GetValue<bool>());

        var proposed = new AgentConfig { Powerwall = { Host = "192.168.1.50", Password = null } };
        Assert.True(PowerwallConfig.KeepPassword(proposed, new PowerwallConfig { Password = "QWXYZ" }));
        Assert.Equal("QWXYZ", proposed.Powerwall.Password);
        var cleared = new AgentConfig { Powerwall = { Password = "" } };
        Assert.False(PowerwallConfig.KeepPassword(cleared, new PowerwallConfig { Password = "QWXYZ" }));
        Assert.Equal("", cleared.Powerwall.Password);
    }

    /// <summary>A Backup Gateway 2: the customer sign-in, a session, and the readings with counters that tests move on.</summary>
    private sealed class Gateway : HttpMessageHandler
    {
        public int Logins;
        public bool SignedIn;
        public string GridStatus = "SystemGridConnected";
        public bool Empty; // the gateway's empty replies: every figure and counter at zero
        public bool NotReady; // or the counters there, every power at 0 and the meters last heard from in the year 0001
        public bool BadGateway; // its 502s
        public double Charge = 81.4;
        private double _solar = 47_884_000, _home = 56_272_000, _import = 32_795_000, _export = 23_323_000, _charge = 7_186_000, _discharge = 6_123_000;

        public void Add(double solar, double home, double import, double export, double charge, double discharge)
        {
            _solar += solar; _home += home; _import += import; _export += export; _charge += charge; _discharge += discharge;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/login/Basic")
            {
                Logins++;
                var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
                if (body.GetProperty("username").GetString() == "customer" && body.GetProperty("password").GetString() == "QWXYZ")
                {
                    SignedIn = true;
                    return Json("""{"email":"phonebox@localhost","roles":["Home_Owner"],"token":"t"}""");
                }
                return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"code":401,"error":"bad credentials"}""") };
            }
            if (!SignedIn) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (BadGateway) return new HttpResponseMessage(HttpStatusCode.BadGateway);
            if (NotReady && path == "/api/meters/aggregates")
                return Json("""{"site":{"instant_power":0,"energy_imported":32795000,"energy_exported":23323000,"last_communication_time":"0001-01-01T00:00:00Z"},"battery":{"instant_power":0,"energy_imported":7186000,"energy_exported":6123000,"last_communication_time":"0001-01-01T00:00:00Z"},"load":{"instant_power":0,"energy_imported":56272000,"energy_exported":0,"last_communication_time":"0001-01-01T00:00:00Z"},"solar":{"instant_power":0,"energy_imported":20700,"energy_exported":47884000,"last_communication_time":"0001-01-01T00:00:00Z"}}""");
            if (Empty && path == "/api/meters/aggregates")
                return Json("""{"site":{"instant_power":0,"energy_imported":0,"energy_exported":0},"battery":{"instant_power":0,"energy_imported":0,"energy_exported":0},"load":{"instant_power":0,"energy_imported":0,"energy_exported":0},"solar":{"instant_power":0,"energy_imported":0,"energy_exported":0}}""");
            return path switch
            {
                "/api/meters/aggregates" => Json($$$"""
                    {"site":{"instant_power":-2200,"energy_imported":{{{_import}}},"energy_exported":{{{_export}}}},
                     "battery":{"instant_power":-2300,"energy_imported":{{{_charge}}},"energy_exported":{{{_discharge}}}},
                     "load":{"instant_power":1900,"energy_imported":{{{_home}}},"energy_exported":0},
                     "solar":{"instant_power":6400,"energy_imported":20700,"energy_exported":{{{_solar}}}}}
                    """),
                "/api/system_status/soe" => Json("{\"percentage\":" + Charge.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"),
                "/api/system_status/grid_status" => Json($$"""{"grid_status":"{{GridStatus}}","grid_services_active":false}"""),
                "/api/system_status" => Json("""{"nominal_full_pack_energy":42625,"nominal_energy_remaining":34300,"available_blocks":3,"battery_blocks":[{},{},{}]}"""),
                "/api/operation" => Json("""{"real_mode":"self_consumption","backup_reserve_percent":100}"""),
                "/api/site_info" => Json("""{"site_name":"Example Home","grid_code":{"utility":"LUMA Energy"}}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
