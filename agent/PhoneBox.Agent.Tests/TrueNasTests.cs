using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>
/// The TrueNAS widget: the API's recorded answers become what the phone gets, a server is connected to only while a widget
/// shows it, the key goes only to the pinned certificate (never on the first Test, never to another certificate), and the
/// address, the user, the key and the system serial never reach the phone.
/// </summary>
public sealed class TrueNasTests : IDisposable
{
    private readonly string _configPath = Path.Combine(Path.GetTempPath(), $"phonebox-truenas-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        try { File.Delete(_configPath); } catch (IOException) { }
    }

    private static JsonObject Recorded() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "truenas-25.04.json")))!.AsObject();

    private static JsonElement Answer(string method) => JsonDocument.Parse(Recorded()[method]!.ToJsonString()).RootElement.Clone();

    [Fact(DisplayName = "system.info: name, version, uptime, model, threads and load; never the serial")]
    public void ParsesTheSystem()
    {
        var info = TrueNasReport.Info(Answer("system.info"), now: 1000)!;
        Assert.Equal("nas", info.Hostname);
        Assert.Equal("25.04.2.6", info.Version);
        Assert.Equal(1714065, info.UptimeSec);
        Assert.Equal(1000, info.UptimeAt);
        Assert.Equal(16, info.Cores);
        Assert.Equal([0.57, 0.7, 0.7], info.Load);
        Assert.DoesNotContain("SERIAL", JsonSerializer.Serialize(info));
    }

    [Fact(DisplayName = "Pools: usable space from the root dataset, layout, disks, errors and the last scan")]
    public void ParsesThePools()
    {
        var pools = TrueNasReport.Pools(Answer("pool.query"), Answer("pool.dataset.query"));
        Assert.Equal(["tank", "fast"], pools.Select(p => p.Name));

        var tank = pools[0];
        Assert.Equal("ONLINE", tank.Status);
        Assert.True(tank.Healthy);
        Assert.Equal(11140636442624, tank.Used);
        Assert.Equal(11140636442624 + 11845136662528, tank.Size); // used + available, as the web interface shows it
        Assert.Equal("RAIDZ1", tank.Layout);
        Assert.Equal(1, tank.Vdevs);
        Assert.Equal(4, tank.Disks);
        Assert.Equal(0, tank.Errors);
        Assert.Equal(new TrueNasScan("SCRUB", "FINISHED", 1796512003000, null, 0), tank.Scan);

        var fast = pools[1];
        Assert.Equal("DEGRADED", fast.Status);
        Assert.False(fast.Healthy);
        Assert.Equal("MIRROR", fast.Layout);
        Assert.Equal(2, fast.Disks);
        Assert.Equal(6, fast.Errors); // the vdev's 2 + 1 and its faulted disk's 2 + 1
        Assert.Equal(new TrueNasScan("RESILVER", "SCANNING", null, 41.3, 0), fast.Scan);

        // without the datasets (a key that may not read them), the vdevs' raw size stands in
        var raw = TrueNasReport.Pools(Answer("pool.query"), null)[0];
        Assert.Equal(13305649770496, raw.Used);
        Assert.Equal(31885837205504, raw.Size);
    }

    [Fact(DisplayName = "The boot pool reads like a pool; the live feed sums the interfaces that are up")]
    public void ParsesBootAndLive()
    {
        var boot = TrueNasReport.Pool(Answer("boot.get_state"))!;
        Assert.Equal("boot-pool", boot.Name);
        Assert.Equal(24834400256, boot.Used);
        Assert.Equal(238370684928, boot.Size);
        Assert.Equal("DISK", boot.Layout);

        var live = TrueNasReport.Live(Answer("reporting.realtime"), now: 5)!;
        Assert.Equal(12.6, live.Cpu);
        Assert.Equal(59.0, live.CpuTemp);
        Assert.Equal(33518276608, live.MemTotal);
        Assert.Equal(7038345216, live.MemAvailable);
        Assert.Equal(5868065416, live.Arc);
        Assert.Equal(10501 + 499, live.Rx); // enp6s0 is down
        Assert.Equal(143063 + 937, live.Tx);
        Assert.Equal(5, live.At);
    }

    [Fact(DisplayName = "Bad answers are left out, not guessed")]
    public void BadAnswers()
    {
        Assert.Null(TrueNasReport.Info(JsonDocument.Parse("[]").RootElement, 0));
        Assert.Empty(TrueNasReport.Pools(JsonDocument.Parse("{}").RootElement, null));
        Assert.Null(TrueNasReport.Pool(JsonDocument.Parse("""{"status":"ONLINE"}""").RootElement)); // no name
        var odd = TrueNasReport.Pool(JsonDocument.Parse("""{"name":"p","healthy":"yes","size":-1,"allocated":"9","topology":[],"scan":{"state":7}}""").RootElement)!;
        Assert.Null(odd.Healthy);
        Assert.Null(odd.Size);
        Assert.Null(odd.Used);
        Assert.Null(odd.Layout);
        Assert.Null(odd.Scan);
        var live = TrueNasReport.Live(JsonDocument.Parse("""{"cpu":{"cpu":{"usage":"high","temp":900}},"interfaces":{"x":5}}""").RootElement, 1)!;
        Assert.Null(live.Cpu);
        Assert.Null(live.CpuTemp);
        Assert.Null(live.Rx);
    }

    [Fact(DisplayName = "Servers are local only, named uniquely, at most four; the user and key are cleaned and the key is write-only")]
    public void ConfigRules()
    {
        var c = TrueNasConfig.Normalized(new TrueNasConfig
        {
            Enabled = true,
            Servers = [
                new() { Name = "NAS", Host = "192.168.1.85", Port = 343, Username = " phonebox ", ApiKey = " 1-abc ", Fingerprint = "AA:" + new string('b', 62) },
                new() { Name = "Cloud", Host = "8.8.8.8", Username = "u", ApiKey = "k" },
                new() { Name = "NAS", Host = "192.168.1.86", Port = 99999, Username = "bad user", ApiKey = "with space" },
                new() { Host = "truenas.local" },
                new() { Name = "5", Host = "10.0.0.5" }, new() { Name = "6", Host = "10.0.0.6" },
            ],
        });
        Assert.Equal(["NAS", "NAS 2", "TrueNAS", "5"], c.Servers.Select(s => s.Name));
        Assert.Equal(343, c.Servers[0].Port);
        Assert.Equal("phonebox", c.Servers[0].Username);
        Assert.Equal("1-abc", c.Servers[0].ApiKey);
        Assert.Equal("aa" + new string('b', 62), c.Servers[0].Fingerprint);
        Assert.Equal(443, c.Servers[1].Port);
        Assert.Null(c.Servers[1].Username);
        Assert.Null(c.Servers[1].ApiKey);

        var json = JsonSerializer.SerializeToNode(new { trueNas = c }, ConfigStore.WriteOpts)!.AsObject();
        TrueNasConfig.Redact(json);
        Assert.DoesNotContain("1-abc", json.ToJsonString());
        Assert.True(json["trueNas"]!["servers"]![0]!["apiKeySet"]!.GetValue<bool>());
        Assert.False(json["trueNas"]!["servers"]![1]!["apiKeySet"]!.GetValue<bool>());

        // a save without the key keeps it for the same server, never for a changed address, port or user
        var proposed = new AgentConfig
        {
            TrueNas = new()
            {
                Servers = [
                    new() { Name = "NAS", Host = "192.168.1.85", Port = 343, Username = "phonebox" },
                    new() { Name = "NAS 2", Host = "192.168.1.85", Port = 443, Username = "phonebox" },
                    new() { Name = "NAS 3", Host = "192.168.1.85", Port = 343, Username = "root" },
                ],
            },
        };
        Assert.True(TrueNasConfig.KeepApiKeys(proposed, c));
        Assert.Equal("1-abc", proposed.TrueNas.Servers[0].ApiKey);
        Assert.Null(proposed.TrueNas.Servers[1].ApiKey);
        Assert.Null(proposed.TrueNas.Servers[2].ApiKey);
        Assert.True(ConfigStore.KeepWriteOnly(new AgentConfig { TrueNas = new() { Servers = [new() { Name = "NAS", Host = "192.168.1.85", Port = 343, Username = "phonebox" }] } }, new AgentConfig { TrueNas = c }));
    }

    [Fact(DisplayName = "Settings saved before there was a server type load unchanged, every server a TrueNAS one")]
    public void SettingsWithoutATypeLoadUnchanged()
    {
        // the trueNas section and a widget as 0.11.8 saved them: no "type" anywhere
        var pin = new string('a', 64);
        var store = new ConfigStore(_configPath);
        Assert.Null(store.Save($$"""
            { "trueNas": { "enabled": true, "servers": [
                { "name": "NAS", "host": "192.168.1.85", "port": 343, "username": "phonebox", "apiKey": "1-abc", "fingerprint": "{{pin}}" },
                { "name": "Backup", "host": "192.168.1.86" } ] },
              "pages": [ { "id": "p", "title": "P", "widgets": [ { "type": "truenas", "options": { "server": "Backup", "show": "pools" } } ] } ] }
            """));
        var n = store.Get().TrueNas;
        Assert.True(n.Enabled);
        Assert.Equal(["NAS", "Backup"], n.Servers.Select(s => s.Name));
        Assert.All(n.Servers, s => Assert.Equal(TrueNasConfig.TrueNasType, s.Type));
        var nas = n.Servers[0];
        Assert.Equal(("192.168.1.85", 343, "phonebox", "1-abc", pin), (nas.Host, nas.Port, nas.Username, nas.ApiKey, nas.Fingerprint));
        Assert.Equal(TrueNasMonitor.Views.Pools, TrueNasMonitor.Shown(store.Get())["Backup"].Views);

        // the saved file now names the type, and the phone is told each server's type
        Assert.Equal("truenas", JsonNode.Parse(File.ReadAllText(_configPath))!["trueNas"]!["servers"]![0]!["type"]!.GetValue<string>());
        var monitor = new TrueNasMonitor(store, NullLogger<TrueNasMonitor>.Instance);
        var phone = JsonSerializer.SerializeToNode(monitor.Snapshot(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsArray();
        Assert.All(phone, s => Assert.Equal("truenas", s!["type"]!.GetValue<string>()));

        // the type is read in any case, and a value this version does not know is TrueNAS, as before there was a type
        foreach (var type in new[] { "TrueNAS", " truenas ", "", "a-later-type" })
            Assert.Equal(TrueNasConfig.TrueNasType, TrueNasConfig.Normalized(new TrueNasServer { Host = "10.0.0.5", Type = type })!.Type);
    }

    [Fact(DisplayName = "Review fixes: a null port, a renamed row beside a twin, odd error numbers, any Show but pools")]
    public void ReviewFixes()
    {
        // a hand-edited "port": null costs only the port, not the settings file
        var store = new ConfigStore(_configPath);
        Assert.Null(store.Save("""{ "trueNas": { "enabled": true, "servers": [ { "name": "NAS", "host": "192.168.1.85", "port": null } ] } }"""));
        Assert.Equal(443, store.Get().TrueNas.Servers.Single().Port);

        // two rows at one address, port and user: a renamed one gets neither row's key
        var stored = TrueNasConfig.Normalized(new TrueNasConfig
        {
            Servers = [
                new() { Name = "A", Host = "192.168.1.10", Username = "pb", ApiKey = "1-a", Fingerprint = new string('a', 64) },
                new() { Name = "B", Host = "192.168.1.10", Username = "pb", ApiKey = "2-b", Fingerprint = new string('b', 64) },
            ],
        });
        var renamed = new AgentConfig { TrueNas = new() { Servers = [new() { Name = "C", Host = "192.168.1.10", Username = "pb" }] } };
        Assert.False(TrueNasConfig.KeepApiKeys(renamed, stored));
        Assert.Null(renamed.TrueNas.Servers[0].ApiKey);
        Assert.Null(TrueNasConfig.ForTest(new TrueNasServer { Name = "C", Host = "192.168.1.10", Username = "pb" }, stored)!.ApiKey);
        // B renamed onto A: two rows named A, so neither takes A's key
        var onto = new AgentConfig { TrueNas = new() { Servers = [new() { Name = "A", Host = "192.168.1.10", Username = "pb" }, new() { Name = "a", Host = "192.168.1.10", Username = "pb" }] } };
        Assert.False(TrueNasConfig.KeepApiKeys(onto, stored));
        Assert.All(onto.TrueNas.Servers, s => Assert.Null(s.ApiKey));
        Assert.Equal("2-b", TrueNasConfig.ForTest(new TrueNasServer { Name = "B", Host = "192.168.1.10", Username = "pb" }, stored)!.ApiKey);

        // an error whose numbers are not numbers is still classified, never thrown
        Assert.Equal("version", TrueNasRpc.ErrorKind(Json("""{"code":-32601,"data":{"error":"ENOENT"}}""")));
        Assert.Equal("other", TrueNasRpc.ErrorKind(Json("""{"code":"x","data":{"error":"13"}}""")));
        Assert.Equal("role", TrueNasRpc.ErrorKind(Json("""{"code":-32001,"data":{"error":13}}""")));

        // the phone draws the overview for anything but "pools": the agent subscribes for it too
        var c = JsonSerializer.Deserialize<AgentConfig>("""
            { "trueNas": { "enabled": true, "servers": [ { "name": "NAS", "host": "192.168.1.85" } ] },
              "pages": [ { "id": "p", "title": "P", "widgets": [ { "type": "truenas", "options": { "show": "Overview" } } ] } ] }
            """, ConfigStore.ReadOpts)!;
        Assert.Equal(TrueNasMonitor.Views.Overview, TrueNasMonitor.Shown(c)["NAS"].Views);
    }

    [Fact(DisplayName = "alert.list: the dismissed ones left out, the most severe first, the text TrueNAS shows")]
    public void ParsesTheAlerts()
    {
        var alerts = TrueNasReport.Alerts(Answer("alert.list"));
        Assert.Equal(["CRITICAL", "WARNING"], alerts.Select(a => a.Level));
        Assert.Equal("Space usage for pool \"tank\" is 91%.", alerts[0].Text);
        Assert.Equal(1797628561000, alerts[1].At); // the last occurrence, not the first
        Assert.DoesNotContain("\n", alerts[1].Text); // control characters are dropped
        // a level TrueNAS might add later counts as INFO; anything not an object is skipped
        var odd = TrueNasReport.Alerts(JsonDocument.Parse("""[1, {"level": "LOUD", "formatted": "x"}]""").RootElement);
        Assert.Equal("INFO", Assert.Single(odd).Level);
    }

    [Fact(DisplayName = "Disks: the stored disktemp graph matched to each disk, without its identifier or serial")]
    public void ParsesTheDisks()
    {
        var disks = TrueNasReport.Disks(Answer("disk.query"), Answer("reporting.netdata_get_data"));
        Assert.Equal(["sda", "nvme0n1", "nvme1n1"], disks.Select(d => d.Name));
        Assert.Equal(("boot-pool", 38.0, 38.0, 39.0), (disks[0].Pool, disks[0].Temp, disks[0].Min, disks[0].Max)); // the last reading that is not null
        Assert.Equal(("fast", 44.0, 43.0, 47.0), (disks[2].Pool, disks[2].Temp, disks[2].Min, disks[2].Max));
        var phone = JsonSerializer.Serialize(disks);
        Assert.DoesNotContain("serial_lunid", phone);
        Assert.DoesNotContain("0000001", phone);
        // no graph (a key that may not read it): the disks still show, without a temperature
        Assert.All(TrueNasReport.Disks(Answer("disk.query"), null), d => Assert.Null(d.Temp));
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact(DisplayName = "A login without a system report is not a success, and a refused live feed leaves the pools")]
    public async Task NoReportAndARefusedLiveFeed()
    {
        await using var nas = await FakeTrueNas.StartAsync();
        var server = new TrueNasServer { Host = "127.0.0.1", Port = nas.Port, Username = "phonebox", ApiKey = "1-good", Fingerprint = nas.Fingerprint };
        nas.Answers["system.info"] = null;
        Assert.Equal("notTrueNas", (await TrueNasMonitor.TestAsync(server, CancellationToken.None)).ErrorKind);
        nas.Answers.Clear();

        nas.Denied.Add("core.subscribe");
        var store = new ConfigStore(_configPath);
        Assert.Null(store.Save($$"""
            { "trueNas": { "enabled": true, "servers": [ { "name": "NAS", "host": "127.0.0.1", "port": {{nas.Port}}, "username": "phonebox", "apiKey": "1-good", "fingerprint": "{{nas.Fingerprint}}" } ] },
              "pages": [ { "id": "p", "title": "P", "widgets": [ { "type": "truenas", "x": 0, "y": 0, "w": 4, "h": 3 } ] } ] }
            """));
        var monitor = new TrueNasMonitor(store, NullLogger<TrueNasMonitor>.Instance)
        {
            PollEvery = TimeSpan.FromMilliseconds(200), ConfigCheck = TimeSpan.FromMilliseconds(50), FirstRetry = TimeSpan.FromMilliseconds(100),
        };
        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Until(() => monitor.Snapshot().Single() is { State: "connected", Pools.Count: 2 });
            Assert.Null(monitor.Snapshot().Single().Live);
        }
        finally { await monitor.StopAsync(CancellationToken.None); }
    }

    [Fact(DisplayName = "A Test reuses the saved key only with the saved pin, never for a server without one")]
    public void TheSavedKeyGoesOnlyWhereThePinGoes()
    {
        var pin = new string('c', 64);
        var stored = TrueNasConfig.Normalized(new TrueNasConfig
        {
            Servers = [
                new() { Name = "A", Host = "192.168.1.10", Username = "pb", ApiKey = "1-key", Fingerprint = pin },
                new() { Name = "B", Host = "192.168.1.11", Username = "pb", ApiKey = "2-key" },
            ],
        });
        // the page left the key out and sent another pin: the saved key goes with the saved pin only
        var a = TrueNasConfig.ForTest(new TrueNasServer { Name = "A", Host = "192.168.1.10", Username = "pb", Fingerprint = new string('d', 64) }, stored)!;
        Assert.Equal("1-key", a.ApiKey);
        Assert.Equal(pin, a.Fingerprint);
        // a saved server without a pin: its key is not sent anywhere until a pin is read and the key typed again
        var b = TrueNasConfig.ForTest(new TrueNasServer { Name = "B", Host = "192.168.1.11", Username = "pb" }, stored)!;
        Assert.Null(b.ApiKey);
        // a typed key is used as typed; "" is a key removed on the page
        Assert.Equal("typed", TrueNasConfig.ForTest(new TrueNasServer { Host = "192.168.1.10", Username = "pb", ApiKey = "typed" }, stored)!.ApiKey);
        Assert.Null(TrueNasConfig.ForTest(new TrueNasServer { Host = "192.168.1.10", Username = "pb", ApiKey = "" }, stored)!.ApiKey);
    }

    [Fact(DisplayName = "The settings file's section is \"trueNas\" and is off unless it says true; the key never reaches the phone's settings")]
    public void SavedSection()
    {
        var store = new ConfigStore(_configPath);
        Assert.False(store.Get().TrueNas.Enabled);
        Assert.Null(store.Save("""{ "trueNas": { "enabled": "yes", "servers": [ { "name": "NAS", "host": "192.168.1.85", "username": "pb", "apiKey": "1-secret" } ] } }"""));
        Assert.False(store.Get().TrueNas.Enabled);
        Assert.Null(store.Save("""{ "trueNas": { "enabled": true, "servers": [ { "name": "NAS", "host": "192.168.1.85", "username": "pb", "apiKey": "1-secret" } ] } }"""));
        Assert.True(store.Get().TrueNas.Configured);
        Assert.Equal("1-secret", store.Get().TrueNas.Servers.Single().ApiKey);
        Assert.DoesNotContain("1-secret", JsonSerializer.Serialize(store.Get().ToPublic()));
    }

    [Fact(DisplayName = "Only /api/truenas is reachable from the phone; the test stays on this computer")]
    public void LanAllowList()
    {
        Assert.True(Lan.AllowedOverLan(new PathString("/api/truenas")));
        Assert.False(Lan.AllowedOverLan(new PathString("/api/truenas/test")));
    }

    [Fact(DisplayName = "A widget shows the named server or the first; only an overview asks for the live feed")]
    public void WhatIsShown()
    {
        AgentConfig Config(params string[] widgets) => JsonSerializer.Deserialize<AgentConfig>($$"""
            { "trueNas": { "enabled": true, "servers": [ { "name": "Main", "host": "192.168.1.85" }, { "name": "Backup", "host": "192.168.1.86" } ] },
              "pages": [ { "id": "p", "title": "P", "widgets": [ {{string.Join(",", widgets)}} ] },
                         { "id": "off", "title": "Off", "enabled": false, "widgets": [ { "type": "truenas", "options": { "server": "Backup", "show": "overview" } } ] } ] }
            """, ConfigStore.ReadOpts)!;
        Assert.Empty(TrueNasMonitor.Shown(Config("""{ "type": "clock" }""")));
        var first = TrueNasMonitor.Shown(Config("""{ "type": "truenas" }"""));
        Assert.Equal(["Main"], first.Keys);
        Assert.Equal(TrueNasMonitor.Views.Overview, first["Main"].Views); // the default view is the overview
        var pools = TrueNasMonitor.Shown(Config("""{ "type": "truenas", "options": { "server": "backup", "show": "pools" } }"""));
        Assert.Equal(["Backup"], pools.Keys);
        Assert.Equal(TrueNasMonitor.Views.Pools, pools["Backup"].Views);
        var both = TrueNasMonitor.Shown(Config("""{ "type": "truenas", "options": { "show": "pools" } }""", """{ "type": "truenas", "options": { "show": "overview" } }"""));
        Assert.Equal(TrueNasMonitor.Views.Pools | TrueNasMonitor.Views.Overview, both["Main"].Views);
        var page = TrueNasMonitor.Shown(Config("""{ "type": "truenas", "options": { "show": "alerts" } }""", """{ "type": "truenas", "options": { "show": "disks" } }"""));
        Assert.Equal(TrueNasMonitor.Views.Alerts | TrueNasMonitor.Views.Disks, page["Main"].Views);
        Assert.Empty(TrueNasMonitor.Shown(Config("""{ "type": "truenas", "options": { "server": "Gone" } }""")));
    }

    [Fact]
    public async Task ATestOfATypedPublicAddressSaysWhy()
    {
        var stored = new TrueNasConfig();
        Assert.Equal("notLocal", (await TrueNasMonitor.TestTypedAsync(new TrueNasServer { Host = "8.8.8.8", Username = "u", ApiKey = "k" }, stored, CancellationToken.None)).ErrorKind);
        Assert.Equal("config", (await TrueNasMonitor.TestTypedAsync(new TrueNasServer { Host = "" }, stored, CancellationToken.None)).ErrorKind);
        // the second Test of a saved server that had no pin: its saved key is not sent, and the page asks for it again
        // instead of saying TrueNAS refused it
        await using (var nas = await FakeTrueNas.StartAsync())
        {
            var saved = TrueNasConfig.Normalized(new TrueNasConfig { Servers = [new() { Name = "NAS", Host = "127.0.0.1", Port = nas.Port, Username = "phonebox", ApiKey = "1-good" }] });
            var second = await TrueNasMonitor.TestTypedAsync(new TrueNasServer { Name = "NAS", Host = "127.0.0.1", Port = nas.Port, Username = "phonebox", Fingerprint = nas.Fingerprint }, saved, CancellationToken.None);
            Assert.Equal("config", second.ErrorKind);
        }
        // a name that resolves to an address on the internet: refused before anything is sent
        var r = await TrueNasMonitor.TestAsync(new TrueNasServer { Host = "nas.example", Port = 1, Username = "u", ApiKey = "k" }, CancellationToken.None,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));
        Assert.Equal("notLocal", r.ErrorKind);
    }

    [Fact(DisplayName = "The first Test only reads the certificate: no request, no key; the next one logs in to that certificate only")]
    public async Task TheFirstTestOnlyPins()
    {
        await using var nas = await FakeTrueNas.StartAsync();
        var server = new TrueNasServer { Host = "127.0.0.1", Port = nas.Port, Username = "phonebox", ApiKey = "1-good" };

        var first = await TrueNasMonitor.TestAsync(server, CancellationToken.None);
        Assert.Equal("unpinned", first.ErrorKind);
        Assert.Equal(nas.Fingerprint, first.Fingerprint);
        Assert.Equal(0, nas.Requests); // a handshake only: not even the WebSocket request
        Assert.Empty(nas.Logins);

        server.Fingerprint = first.Fingerprint;
        var ok = await TrueNasMonitor.TestAsync(server, CancellationToken.None);
        Assert.True(ok.Ok, ok.ErrorKind);
        Assert.Equal("nas", ok.Hostname);
        Assert.Equal("25.04.2.6", ok.Version);
        Assert.Equal(["phonebox:1-good"], nas.Logins);
        Assert.Equal(["auth.login_ex", "system.info"], nas.Methods);
    }

    [Fact(DisplayName = "Another certificate is refused before anything is sent, and Test says it changed")]
    public async Task AnotherCertificateIsRefusedBeforeTheKey()
    {
        await using var nas = await FakeTrueNas.StartAsync();
        var r = await TrueNasMonitor.TestAsync(new TrueNasServer { Host = "127.0.0.1", Port = nas.Port, Username = "phonebox", ApiKey = "1-good", Fingerprint = new string('a', 64) }, CancellationToken.None);
        Assert.Equal("pinChanged", r.ErrorKind);
        Assert.Equal(nas.Fingerprint, r.Fingerprint);
        Assert.Equal(0, nas.Requests);
        Assert.Empty(nas.Logins);
    }

    [Fact(DisplayName = "Test tells a refused key, an expired key and a role that may not read apart")]
    public async Task TestKinds()
    {
        await using var nas = await FakeTrueNas.StartAsync();
        TrueNasServer S(string key) => new() { Host = "127.0.0.1", Port = nas.Port, Username = "phonebox", ApiKey = key, Fingerprint = nas.Fingerprint };
        Assert.Equal("auth", (await TrueNasMonitor.TestAsync(S("1-wrong"), CancellationToken.None)).ErrorKind);
        Assert.Equal("expired", (await TrueNasMonitor.TestAsync(S("1-expired"), CancellationToken.None)).ErrorKind);
        nas.Denied.Add("system.info");
        Assert.Equal("role", (await TrueNasMonitor.TestAsync(S("1-good"), CancellationToken.None)).ErrorKind);
        var noKey = S("1-good");
        noKey.ApiKey = null;
        Assert.Equal("config", (await TrueNasMonitor.TestAsync(noKey, CancellationToken.None)).ErrorKind); // no key at all: enter it
        Assert.Equal("config", (await TrueNasMonitor.TestAsync(new TrueNasServer { Host = "127.0.0.1", Port = nas.Port, ApiKey = "1-good", Fingerprint = nas.Fingerprint }, CancellationToken.None)).ErrorKind);
        Assert.Equal("config", (await TrueNasMonitor.TestAsync(null, CancellationToken.None)).ErrorKind);
    }

    [Fact(DisplayName = "A server is connected to only while a widget shows it; the live feed only for an overview; the phone gets no address, user, key or serial")]
    public async Task ConnectsOnlyWhileShown()
    {
        await using var nas = await FakeTrueNas.StartAsync();
        var store = new ConfigStore(_configPath);
        string Config(string? show) => $$"""
            { "trueNas": { "enabled": true, "servers": [ { "name": "NAS", "host": "127.0.0.1", "port": {{nas.Port}}, "username": "phonebox", "apiKey": "1-good", "fingerprint": "{{nas.Fingerprint}}" } ] },
              "pages": [ { "id": "p", "title": "P", "widgets": [ {{(show is null ? """{ "type": "clock", "x": 0, "y": 0, "w": 4, "h": 3 }""" : $$"""{ "type": "truenas", "x": 0, "y": 0, "w": 4, "h": 3, "options": { "show": "{{show}}" } }""")}} ] } ] }
            """;
        Assert.Null(store.Save(Config(null)));
        var monitor = new TrueNasMonitor(store, NullLogger<TrueNasMonitor>.Instance)
        {
            PollEvery = TimeSpan.FromMilliseconds(200), ConfigCheck = TimeSpan.FromMilliseconds(50), FirstRetry = TimeSpan.FromMilliseconds(100),
        };
        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(400);
            Assert.Equal(0, nas.Requests); // no widget: no connection at all
            Assert.Equal("off", monitor.Snapshot().Single().State);

            // pools only: read, but no live feed
            Assert.Null(store.Save(Config("pools")));
            await Until(() => monitor.Snapshot().Single() is { State: "connected", Pools.Count: 2 }, () => JsonSerializer.Serialize(monitor.Snapshot()) + " " + string.Join(",", nas.Methods) + " req=" + nas.Requests);
            var s = monitor.Snapshot().Single();
            Assert.Equal("nas", s.Info!.Hostname);
            Assert.Equal("boot-pool", s.Boot!.Name);
            Assert.Null(s.Live);
            Assert.DoesNotContain("core.subscribe", nas.Methods);
            Assert.All(nas.Methods, m => Assert.Contains(m, (string[])["auth.login_ex", "system.info", "pool.query", "pool.dataset.query", "boot.get_state", "core.subscribe"]));

            // an overview: the live feed comes in
            Assert.Null(store.Save(Config("overview")));
            await Until(() => monitor.Snapshot().Single().Live is { Cpu: 12.6 });
            Assert.Contains("core.subscribe", nas.Methods);

            var phone = JsonSerializer.Serialize(new { enabled = true, servers = monitor.Snapshot() });
            Assert.DoesNotContain("127.0.0.1", phone);
            Assert.DoesNotContain("1-good", phone);
            Assert.DoesNotContain("phonebox", phone);
            Assert.DoesNotContain("SERIAL", phone);
            Assert.DoesNotContain(nas.Fingerprint, phone);
            // neither the alerts nor the disks were asked for: no widget shows them
            Assert.DoesNotContain("alert.list", nas.Methods);
            Assert.DoesNotContain("disk.query", nas.Methods);

            // the alerts and the disks: asked for once a widget shows them; never a SMART query
            Assert.Null(store.Save(Config("disks").Replace("""{ "type": "truenas",""", """{ "type": "truenas", "x": 4, "y": 0, "w": 4, "h": 3, "options": { "show": "alerts" } }, { "type": "truenas",""")));
            await Until(() => monitor.Snapshot().Single() is { Alerts.Count: 2, Disks.Count: 3 });
            Assert.Equal(45.0, monitor.Snapshot().Single().Disks![1].Temp);
            Assert.DoesNotContain("disk.temperatures", nas.Methods);
            Assert.DoesNotContain("disk.temperature", nas.Methods);
            Assert.DoesNotContain("serial_lunid", JsonSerializer.Serialize(monitor.Snapshot()));

            // the widget goes away: the connection closes and nothing more is asked
            Assert.Null(store.Save(Config(null)));
            await Until(() => monitor.Snapshot().Single().State == "off");
            await Until(() => nas.Open == 0);
            var count = nas.Methods.Count;
            await Task.Delay(500);
            Assert.Equal(count, nas.Methods.Count);
        }
        finally { await monitor.StopAsync(CancellationToken.None); }
    }

    [Fact(DisplayName = "A wrong key shows as an auth error, and a changed certificate as pinChanged, without the key being sent")]
    public async Task ErrorsOnTheWidget()
    {
        await using var nas = await FakeTrueNas.StartAsync();
        var store = new ConfigStore(_configPath);
        string Config(string key, string pin) => $$"""
            { "trueNas": { "enabled": true, "servers": [ { "name": "NAS", "host": "127.0.0.1", "port": {{nas.Port}}, "username": "phonebox", "apiKey": "{{key}}", "fingerprint": "{{pin}}" } ] },
              "pages": [ { "id": "p", "title": "P", "widgets": [ { "type": "truenas", "x": 0, "y": 0, "w": 4, "h": 3, "options": { "show": "pools" } } ] } ] }
            """;
        Assert.Null(store.Save(Config("1-wrong", nas.Fingerprint)));
        var monitor = new TrueNasMonitor(store, NullLogger<TrueNasMonitor>.Instance)
        {
            PollEvery = TimeSpan.FromMilliseconds(200), ConfigCheck = TimeSpan.FromMilliseconds(50), FirstRetry = TimeSpan.FromMilliseconds(100),
        };
        await monitor.StartAsync(CancellationToken.None);
        try
        {
            await Until(() => monitor.Snapshot().Single() is { State: "error", ErrorKind: "auth" });
            Assert.DoesNotContain("system.info", nas.Methods); // nothing is read without a login

            var logins = nas.Logins.Count;
            Assert.Null(store.Save(Config("1-good", new string('e', 64))));
            await Until(() => monitor.Snapshot().Single() is { State: "error", ErrorKind: "pinChanged" });
            Assert.Equal(logins, nas.Logins.Count); // the key never went to the other certificate
        }
        finally { await monitor.StopAsync(CancellationToken.None); }
    }

    private static async Task Until(Func<bool> condition, Func<string>? why = null)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), why?.Invoke());
    }

    /// <summary>
    /// A TrueNAS API on loopback: HTTPS with a self-signed certificate, JSON-RPC 2.0 over a WebSocket on /api/current,
    /// answering from the recorded fixture. It keeps every WebSocket request, method and login it gets.
    /// </summary>
    private sealed class FakeTrueNas : IAsyncDisposable
    {
        private WebApplication _app = null!;
        private readonly ConcurrentQueue<string> _methods = new();
        private readonly ConcurrentQueue<string> _logins = new();
        private int _requests, _open;
        public int Port { get; private set; }
        public string Fingerprint { get; private set; } = "";
        public int Requests => Volatile.Read(ref _requests);
        public int Open => Volatile.Read(ref _open);
        public List<string> Methods => [.. _methods];
        public List<string> Logins => [.. _logins];
        /// <summary>Methods answered with EACCES, as for a key whose role may not call them.</summary>
        public ConcurrentBag<string> Denied { get; } = [];
        /// <summary>Answers that replace the recorded ones, by method (null answers a JSON null).</summary>
        public ConcurrentDictionary<string, JsonNode?> Answers { get; } = new();

        public static async Task<FakeTrueNas> StartAsync()
        {
            var nas = new FakeTrueNas();
            var cert = Certificate();
            nas.Fingerprint = Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant();
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(cert)));
            nas._app = builder.Build();
            nas._app.UseWebSockets();
            nas._app.Map("/api/current", nas.ServeAsync);
            await nas._app.StartAsync();
            nas.Port = new Uri(nas._app.Urls.First()).Port;
            return nas;
        }

        private async Task ServeAsync(HttpContext ctx)
        {
            Interlocked.Increment(ref _requests);
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            Interlocked.Increment(ref _open);
            var recorded = Recorded();
            var send = new SemaphoreSlim(1, 1);
            var loggedIn = false;
            using var stop = new CancellationTokenSource();
            async Task Send(JsonNode msg)
            {
                await send.WaitAsync();
                try { await ws.SendAsync(Encoding.UTF8.GetBytes(msg.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None); }
                finally { send.Release(); }
            }
            try
            {
                var buffer = new byte[65536];
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buffer, CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    var req = JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, r.Count))!;
                    var id = req["id"]!.GetValue<long>();
                    var method = req["method"]!.GetValue<string>();
                    _methods.Enqueue(method);
                    JsonNode Result(JsonNode? result) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
                    JsonNode Error(int errno, string reason) => new JsonObject
                    {
                        ["jsonrpc"] = "2.0", ["id"] = id,
                        ["error"] = new JsonObject { ["code"] = -32001, ["message"] = "Method call error", ["data"] = new JsonObject { ["error"] = errno, ["reason"] = reason } },
                    };
                    if (method == "auth.login_ex")
                    {
                        var p = req["params"]![0]!;
                        var key = p["api_key"]!.GetValue<string>();
                        _logins.Enqueue(p["username"]!.GetValue<string>() + ":" + key);
                        var type = p["username"]!.GetValue<string>() == "phonebox" && key == "1-good" ? "SUCCESS" : key == "1-expired" ? "EXPIRED" : "AUTH_ERR";
                        loggedIn = type == "SUCCESS";
                        await Send(Result(new JsonObject { ["response_type"] = type }));
                        continue;
                    }
                    if (!loggedIn) { await Send(Error(207, "Not authenticated")); continue; }
                    if (Denied.Contains(method)) { await Send(Error(13, "Not authorized")); continue; }
                    if (method == "core.subscribe")
                    {
                        await Send(Result(JsonValue.Create("sub-1")));
                        var fields = recorded["reporting.realtime"]!.DeepClone();
                        _ = Task.Run(async () =>
                        {
                            while (!stop.IsCancellationRequested && ws.State == WebSocketState.Open)
                            {
                                try
                                {
                                    await Send(new JsonObject
                                    {
                                        ["jsonrpc"] = "2.0", ["method"] = "collection_update",
                                        ["params"] = new JsonObject { ["msg"] = "added", ["collection"] = "reporting.realtime", ["fields"] = fields.DeepClone() },
                                    });
                                    await Task.Delay(50, stop.Token);
                                }
                                catch (Exception) { return; }
                            }
                        });
                        continue;
                    }
                    if (Answers.TryGetValue(method, out var replaced)) { await Send(Result(replaced?.DeepClone())); continue; }
                    await Send(recorded[method] is { } answer ? Result(answer.DeepClone()) : new JsonObject
                    {
                        ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method does not exist" },
                    });
                }
            }
            catch (Exception) { /* the client went away */ }
            finally
            {
                stop.Cancel();
                Interlocked.Decrement(ref _open);
            }
        }

        private static X509Certificate2 Certificate()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var req = new CertificateRequest("CN=truenas_default", key, HashAlgorithmName.SHA256);
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
            using var made = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            // Windows' TLS wants the key in the user's store, not an ephemeral one (as in BambuCameraTests)
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
