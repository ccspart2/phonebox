using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Lights widget's agent side, against answers written after the Elgato lights' HTTP interface.</summary>
public sealed class LightsTests
{
    private const string KeyLight = """{"numberOfLights":1,"lights":[{"on":1,"brightness":42,"temperature":213}]}""";
    private const string Strip = """{"numberOfLights":1,"lights":[{"on":0,"brightness":80,"hue":120.0,"saturation":60.0}]}""";
    private const string Info = """{"productName":"Elgato Key Light Air","hardwareBoardType":200,"serialNumber":"XX00","displayName":"Desk"}""";

    private sealed class Fixture : HttpMessageHandler
    {
        private static int _writes;
        private readonly string _file = Path.Combine(Directory.CreateTempSubdirectory("phonebox-lights-").FullName, "config.json");
        public readonly ConfigStore Config;
        public readonly LightsMonitor Monitor;
        public readonly List<string> Calls = [];
        public Func<HttpRequestMessage, HttpResponseMessage>? Override;
        public string Lights = KeyLight;

        public Fixture(bool enabled = true, bool control = true, string light = "", bool page = true, bool cached = false)
        {
            Write(enabled, control, light, page);
            Config = new ConfigStore(_file, cached ? TimeSpan.FromHours(1) : TimeSpan.Zero);
            Monitor = new(Config, NullLogger<LightsMonitor>.Instance, new HttpClient(this, false)) { PollEvery = TimeSpan.Zero };
        }

        public void Write(bool enabled = true, bool control = true, string light = "", bool page = true, string host = "192.168.1.30")
        {
            File.WriteAllText(_file, JsonSerializer.Serialize(new
            {
                lights = new { enabled, elgato = new[] { new { name = "Left", host, port = 9123 }, new { name = "Right", host = "192.168.1.31", port = 9123 } } },
                phones = new[] { new { id = "hall", name = "Hall", pages = new[] { "home" } } },
                pages = new object[] { new { id = "home", title = "Home", widgets = Array.Empty<object>() }, new { id = "desk", title = "Desk", enabled = page, widgets = new[] { new { id = "l1", type = "lights", x = 0, y = 0, w = 4, h = 3, options = new { control, light } } } } },
            }));
            File.SetLastWriteTimeUtc(_file, DateTime.UtcNow.AddSeconds(Interlocked.Increment(ref _writes)));
        }

        public Task<LightsMonitor.Refusal?> Set(string id, bool? on = null, int? brightness = null, int? temperature = null, string? widget = "desk/l1") =>
            Monitor.Set(null, widget, id, on, brightness, temperature, Target(id), new ValueRateGate(), default);
        public string? Target(string id) => Config.Get().Lights.Elgato.Where(l => l.Id == id).Select(Monitor.TargetOf).FirstOrDefault();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content is null ? "" : " " + await r.Content.ReadAsStringAsync(ct);
            lock (Calls) Calls.Add($"{r.Method} {r.RequestUri}{body}");
            return Override?.Invoke(r) ?? Json(r.RequestUri!.AbsolutePath == "/elgato/accessory-info" ? Info : Lights);
        }
    }

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    [Fact]
    public void ALightsAnswerIsReadInKelvinAndAStripWithoutATemperatureHasNone()
    {
        Assert.Equal((true, 42, 4700), ElgatoReport.Parse(KeyLight));
        Assert.Equal((false, 80, null), ElgatoReport.Parse(Strip));
        foreach (var other in new[] { "<html>router</html>", "[]", "{}", """{"lights":[]}""", """{"lights":[{"brightness":5}]}""" })
            Assert.ThrowsAny<JsonException>(() => ElgatoReport.Parse(other));
    }

    [Fact]
    public void EveryTemperatureStaysInTheLightsRange()
    {
        Assert.Equal((143, 344), (ElgatoReport.Mired(7000), ElgatoReport.Mired(2900)));
        Assert.Equal((7000, 2900), (ElgatoReport.Kelvin(143), ElgatoReport.Kelvin(344)));
    }

    [Fact]
    public async Task OnlyLightsAWidgetShowsAreAsked()
    {
        foreach (var f in new[] { new Fixture(enabled: false), new Fixture(page: false), new Fixture(light: "Nobody") })
        {
            await f.Monitor.PollOnce(default);
            Assert.Empty(f.Calls);
            Assert.All(f.Monitor.Snapshot(f.Config.Get().Lights), l => Assert.Equal(LightsMonitor.Off, l.State));
        }
        var one = new Fixture(light: "right");
        await one.Monitor.PollOnce(default);
        Assert.Equal(["GET http://192.168.1.31:9123/elgato/lights"], one.Calls);
        Assert.Equal([LightsMonitor.Off, LightsMonitor.Connected], one.Monitor.Snapshot(one.Config.Get().Lights).Select(l => l.State));
    }

    [Fact]
    public async Task ALightThatTakesItsTimeDoesNotHoldBackTheOthers()
    {
        var f = new Fixture();
        using var hold = new ManualResetEventSlim();
        f.Override = r => { if (r.RequestUri!.Host == "192.168.1.30") hold.Wait(TimeSpan.FromSeconds(10)); return Json(KeyLight); };
        var slow = Task.Run(() => f.Set("left", on: true));
        while (true) { lock (f.Calls) if (f.Calls.Count > 0) break; await Task.Delay(5); }
        await f.Monitor.PollOnce(default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([LightsMonitor.Connecting, LightsMonitor.Connected], f.Monitor.Snapshot(f.Config.Get().Lights).Select(l => l.State));
        hold.Set();
        Assert.Null(await slow);
    }

    [Fact]
    public async Task AChangeIsOnePutAndTheLightIsReadAgain()
    {
        var f = new Fixture();
        Assert.Null(await f.Set("left", on: false));
        Assert.Null(await f.Set("left", brightness: 60));
        Assert.Null(await f.Set("left", temperature: 5000));
        const string url = "http://192.168.1.30:9123/elgato/lights";
        Assert.Equal([$$"""PUT {{url}} {"numberOfLights":1,"lights":[{"on":0}]}""", "GET " + url,
            $$"""PUT {{url}} {"numberOfLights":1,"lights":[{"brightness":60}]}""", "GET " + url,
            $$"""PUT {{url}} {"numberOfLights":1,"lights":[{"temperature":200}]}""", "GET " + url], f.Calls);
        Assert.Equal(42, f.Monitor.Snapshot(f.Config.Get().Lights)[0].Brightness); // what the light says, not what was asked
    }

    [Fact]
    public async Task AChangeNeedsTheAskingWidgetsOwnControlOptionAndItsOwnLight()
    {
        foreach (var (f, id, widget) in new[]
        {
            (new Fixture(control: false), "left", "desk/l1"), (new Fixture(enabled: false), "left", "desk/l1"), (new Fixture(page: false), "left", "desk/l1"),
            (new Fixture(light: "Right"), "left", "desk/l1"), (new Fixture(), "nobody", "desk/l1"), (new Fixture(), "left", "desk/other"), (new Fixture(), "left", null),
            (new Fixture(), "192.168.1.30", "desk/l1"),
        })
        {
            Assert.Equal(LightsMonitor.NotAllowed, await f.Set(id, on: true, widget: widget));
            Assert.Empty(f.Calls);
        }
    }

    [Fact]
    public async Task OnlyOneValueInItsRangeIsTaken()
    {
        var f = new Fixture();
        Assert.Equal(LightsMonitor.BadValue, await f.Set("left"));
        Assert.Equal(LightsMonitor.BadValue, await f.Set("left", on: true, brightness: 10));
        foreach (var b in new[] { 0, 101, -5 }) Assert.Equal(LightsMonitor.BadValue, await f.Set("left", brightness: b));
        foreach (var k in new[] { 0, 2899, 7001 }) Assert.Equal(LightsMonitor.BadValue, await f.Set("left", temperature: k));
        Assert.Empty(f.Calls);
    }

    [Theory]
    [InlineData(false, true, "192.168.1.30")]
    [InlineData(true, false, "192.168.1.30")]
    [InlineData(true, true, "192.168.1.99")]
    public async Task AChangeThatWaitedIsNotSentOnceSettingsTookItAway(bool enabled, bool control, string host)
    {
        var f = new Fixture(cached: true); // the file is edited by hand: nothing tells the store
        using var hold = new ManualResetEventSlim();
        f.Override = r => { hold.Wait(TimeSpan.FromSeconds(2)); return Json(KeyLight); };
        var first = Task.Run(() => f.Set("left", on: true)); // holds the light's turn
        while (true) { lock (f.Calls) if (f.Calls.Count > 0) break; await Task.Delay(5); }
        var second = f.Set("left", on: false);
        Assert.False(second.IsCompleted);
        f.Write(enabled, control, host: host);
        hold.Set();
        Assert.Null(await first);
        Assert.Equal(LightsMonitor.NotAllowed, await second);
        Assert.Single(f.Calls, c => c.StartsWith("PUT"));
    }

    [Theory]
    [InlineData("Right", "192.168.1.30")] // no widget shows it
    [InlineData("", "192.168.1.99")] // another address
    public async Task ALightTakenAwayAndPutBackKeepsItsChangesInOrder(string light, string host)
    {
        var f = new Fixture();
        using var hold = new ManualResetEventSlim();
        f.Override = r => { if (r.RequestUri!.Host == "192.168.1.30") hold.Wait(TimeSpan.FromSeconds(10)); return Json(KeyLight); };
        var first = Task.Run(() => f.Set("left", brightness: 10));
        while (true) { lock (f.Calls) if (f.Calls.Count > 0) break; await Task.Delay(5); }
        var second = f.Set("left", brightness: 20);
        f.Write(light: light, host: host);
        await f.Monitor.PollOnce(default);
        f.Write();
        await f.Monitor.PollOnce(default);
        var third = Task.Run(() => f.Set("left", brightness: 30));
        await Task.Delay(200);
        lock (f.Calls) Assert.Single(f.Calls, c => c.StartsWith("PUT")); // the third waits as well
        hold.Set();
        Assert.Equal([null, null, null], await Task.WhenAll(first, second, third));
        Assert.Equal([10, 20, 30], f.Calls.Where(c => c.StartsWith("PUT")).Select(c => int.Parse(System.Text.RegularExpressions.Regex.Match(c, "brightness\":(\\d+)").Groups[1].Value)));
    }

    [Fact]
    public async Task AChangeIsOnlyForTheLightThePanelShowed()
    {
        var f = new Fixture();
        Task<LightsMonitor.Refusal?> Tap(string? target) => f.Monitor.Set(null, "desk/l1", "left", true, null, null, target, new ValueRateGate(), default);
        var shown = f.Monitor.Snapshot(f.Config.Get().Lights)[0].Target;
        Assert.NotEqual(shown, new Fixture().Target("left")); // the same light on another computer
        Assert.Equal(LightsMonitor.Changed, await Tap(new Fixture().Target("left")));
        Assert.Equal(LightsMonitor.Changed, await Tap("")); // a panel that knows of it but had none
        f.Write(host: "192.168.1.99");
        Assert.Equal(LightsMonitor.Changed, await Tap(shown)); // the id stayed, the light behind it did not
        Assert.Empty(f.Calls);
        Assert.Null(await Tap(f.Target("left")));
        Assert.Null(await Tap(null)); // the app of 0.13.2 sends none
    }

    [Fact]
    public void APhoneGetsOnlyTheLightsItsOwnWidgetsShow()
    {
        string[] Names(Fixture f) => f.Monitor.ForPhone(f.Config.Get(), null).Select(l => l.Name).ToArray();
        Assert.Equal(["Left", "Right"], Names(new()));
        Assert.Equal(["Right"], Names(new(light: "right")));
        Assert.Empty(Names(new(page: false)));
        var f = new Fixture();
        Assert.Empty(f.Monitor.ForPhone(f.Config.Get(), "hall")); // its only page has no Lights widget
    }

    [Fact]
    public async Task ChangesAreLimitedPerLight()
    {
        var f = new Fixture();
        var gate = new ValueRateGate(() => 0);
        for (var i = 0; i < ValueRateGate.PerSecond; i++) Assert.Null(await f.Monitor.Set(null, "desk/l1", "left", true, null, null, f.Target("left"), gate, default));
        Assert.Equal(LightsMonitor.TooFast, await f.Monitor.Set(null, "desk/l1", "left", true, null, null, f.Target("left"), gate, default));
        Assert.Null(await f.Monitor.Set(null, "desk/l1", "right", true, null, null, f.Target("right"), gate, default));
    }

    [Fact]
    public async Task AFailureShowsItsKindDropsTheOldStateAndWaitsBeforeAskingAgain()
    {
        var f = new Fixture(light: "Left");
        await f.Monitor.PollOnce(default);
        f.Override = _ => new(HttpStatusCode.NotFound);
        await f.Monitor.PollOnce(default);
        var l = f.Monitor.Snapshot(f.Config.Get().Lights)[0];
        Assert.Equal((LightsMonitor.Error, "notLight", null), (l.State, l.ErrorKind, l.On));
        await f.Monitor.PollOnce(default);
        Assert.Equal(2, f.Calls.Count); // not asked again at once
        Assert.Equal(LightsMonitor.NotTaken, await f.Set("left", on: true));
    }

    [Fact]
    public async Task AChangedAddressNeverShowsTheOldLightsState()
    {
        var f = new Fixture(light: "Left");
        await f.Monitor.PollOnce(default);
        f.Write(light: "Left", host: "192.168.1.99");
        Assert.Equal(LightsMonitor.Connecting, f.Monitor.Snapshot(f.Config.Get().Lights)[0].State);
        await f.Monitor.PollOnce(default);
        Assert.Equal("GET http://192.168.1.99:9123/elgato/lights", f.Calls[^1]);
    }

    [Fact]
    public async Task TheTestSaysTheProductAndRefusesAPublicAddress()
    {
        var f = new Fixture();
        Assert.Equal(new LightTestResult(true, null, "Elgato Key Light Air"), await f.Monitor.Test(new() { Host = "192.168.1.30" }, default));
        f.Calls.Clear();
        Assert.Equal("notLocal", (await f.Monitor.Test(new() { Host = "8.8.8.8" }, default)).ErrorKind);
        Assert.Empty(f.Calls);
        f.Override = _ => Json("{}");
        Assert.Equal("notLight", (await f.Monitor.Test(new() { Host = "192.168.1.30" }, default)).ErrorKind);
    }

    [Theory]
    [InlineData(-1024, true)]
    [InlineData(1, false)] // the same answer, only longer than the limit
    public async Task TheRealClientStopsAnAnswerThatIsTooLarge(int past, bool ok)
    {
        using var server = TestPorts.Listen();
        var serve = Task.Run(async () =>
        {
            var ctx = await server.GetContextAsync();
            try { await ctx.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Info.PadRight(LightsMonitor.MaxAnswer + past))); ctx.Response.Close(); } catch { } // the client hangs up
        });
        var f = new Fixture();
        var real = new LightsMonitor(f.Config, NullLogger<LightsMonitor>.Instance);
        Assert.Equal(ok, (await real.Test(new() { Host = "127.0.0.1", Port = new Uri(server.Prefixes.Single()).Port }, default)).Ok);
        await serve.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void IdsStayWhenALightIsRenamedAndPublicAddressesAreDropped()
    {
        var c = LightsConfig.Normalized(new() { Elgato = [new() { Name = "Desk", Host = "192.168.1.2" }, new() { Name = "desk", Host = "192.168.1.3", Port = 0 }, new() { Name = "Света", Host = "192.168.1.4" }, new() { Name = "Web", Host = "8.8.8.8" }] });
        Assert.Equal(["desk", "desk-2", "light"], c.Elgato.Select(l => l.Id));
        Assert.Equal(LightsConfig.DefaultPort, c.Elgato[1].Port);
        c.Elgato[0].Name = "Window";
        c.Elgato.Insert(0, new() { Name = "Desk", Host = "192.168.1.5" });
        Assert.Equal(["desk-3", "desk", "desk-2", "light"], LightsConfig.Normalized(c).Elgato.Select(l => l.Id));
    }

    [Fact]
    public async Task ThePhoneNeverGetsAnAddress()
    {
        var f = new Fixture();
        await f.Monitor.PollOnce(default);
        var c = f.Config.Get();
        Assert.DoesNotContain("192.168.1.3", JsonSerializer.Serialize(f.Monitor.Snapshot(c.Lights)));
        Assert.DoesNotContain("192.168.1.3", JsonSerializer.Serialize(c.ToPublic()));
        Assert.True(Lan.AllowedOverLan("/api/lights") && Lan.AllowedOverLan("/api/lights/set/left"));
        Assert.False(Lan.AllowedOverLan("/api/lights/test"));
    }
}
