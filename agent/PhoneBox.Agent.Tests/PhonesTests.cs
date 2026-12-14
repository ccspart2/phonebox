using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

public class PhonesTests
{
    private static AgentConfig Config(object phones)
    {
        var path = Path.Combine(Path.GetTempPath(), $"phonebox-phones-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            pages = new[]
            {
                new { id = "home", title = "Home", widgets = Array.Empty<object>() },
                new { id = "music", title = "Music", widgets = Array.Empty<object>() },
                new { id = "clock", title = "Clock", widgets = Array.Empty<object>() },
            },
            phones,
        }));
        try { return new ConfigStore(path).Get(); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EachPhoneGetsItsPagesInTheUsualOrder()
    {
        var c = Config(new[] { new { id = "desk", name = "Desk", pages = new[] { "clock", "home" } } });
        Assert.Equal(["home", "clock"], c.PagesFor("desk").Select(p => p.Id));
        Assert.Equal(["home", "music", "clock"], c.PagesFor("tablet").Select(p => p.Id)); // not configured: all
        Assert.Equal(["home", "music", "clock"], c.PagesFor(null).Select(p => p.Id));
    }

    [Fact]
    public void UnknownOrEmptySelectionsFallBackToAllPages()
    {
        var c = Config(new object[] { new { id = "a", name = "", pages = new[] { "gone" } }, new { id = "b", name = "", pages = Array.Empty<string>() } });
        Assert.Equal(3, c.PagesFor("a").Count());
        Assert.Equal(3, c.PagesFor("b").Count());
    }

    [Fact]
    public void APhoneKeepsItsOwnViewportBetweenRequests()
    {
        var first = Guid.NewGuid().ToString("N");
        var second = Guid.NewGuid().ToString("N");
        PhoneRegistry.Touch(first, "Tablet", "USB");
        PhoneRegistry.Touch(second, "Phone", "Wi-Fi");
        PhoneRegistry.SetViewport(first, 1138, 711);
        PhoneRegistry.SetViewport(second, 780, 360);
        PhoneRegistry.Touch(first, "Tablet", "USB");
        PhoneRegistry.SetViewport(first, -1, 9000);
        Assert.Equal(new PhoneViewport(1138, 711), PhoneRegistry.All().Single(p => p.Id == first).Viewport);
        Assert.Equal(new PhoneViewport(780, 360), PhoneRegistry.All().Single(p => p.Id == second).Viewport);
        PhoneRegistry.SetViewport(first, 711, 1138);
        Assert.Equal(new PhoneViewport(711, 1138), PhoneRegistry.All().Single(p => p.Id == first).Viewport);
    }

    [Fact]
    public void RegistryIgnoresMalformedIds()
    {
        PhoneRegistry.Touch("abc123", "Pixel 8", "USB");
        PhoneRegistry.Touch("../../etc", "x", "USB");
        PhoneRegistry.Touch(new string('a', 64), "x", "USB");
        Assert.Contains(PhoneRegistry.All(), p => p.Id == "abc123" && p.Model == "Pixel 8");
        Assert.DoesNotContain(PhoneRegistry.All(), p => p.Id.Contains('/') || p.Id.Length > 32);
    }

    [Fact]
    public void AnOlderAppStillRefreshesItsWiFiPairingOverUsbWithoutADeviceId()
    {
        var path = Path.Combine(Path.GetTempPath(), $"phonebox-legacy-{Guid.NewGuid():N}.json");
        var id = "phone" + Guid.NewGuid().ToString("N")[..12];
        File.WriteAllText(path, JsonSerializer.Serialize(new { lan = new { enabled = true, token = "secret-lan-token" } }));
        try
        {
            var store = new ConfigStore(path);
            const string key = "Bearer usb-key-a-0123456789abcdef0123456789abcd";
            var usb = new UsbLink(8767, "unused");
            usb.SetKey("serial-a", key["Bearer ".Length..]);
            var gate = new RequestGate(8765, [], usb, 8766, store, _ => false, NullLogger.Instance);

            // a key no phone has spoken for yet: the refresh waits for the app's other requests
            Assert.False(gate.PhoneAllowed(8767, true, "GET", "/api/pair", "", key, null));
            Assert.True(gate.PhoneAllowed(8767, true, "GET", "/api/state", "", key, id)); // names the phone
            Assert.True(gate.PhoneAllowed(8767, true, "GET", "/api/pair", "", key, null));
            // only that request: anything else still needs the id, and Wi-Fi always does
            Assert.False(gate.PhoneAllowed(8767, true, "GET", "/api/state", "", key, null));
            Assert.False(gate.PhoneAllowed(8767, true, "POST", "/api/pair", "", key, null));
            Assert.False(gate.PhoneAllowed(8766, true, "GET", "/api/pair", "", "Bearer secret-lan-token", null));
            Assert.False(gate.PhoneAllowed(8767, true, "GET", "/api/pair", "", "Bearer some-other-key-0123456789abcdef01234567", null));

            // a disconnected phone gets no new Wi-Fi key this way, and its serial is refused from then on
            store.Save(JsonSerializer.Serialize(new { lan = new { enabled = true, token = "secret-lan-token" }, blockedPhoneIds = new[] { id } }), null, out _);
            Assert.False(gate.PhoneAllowed(8767, true, "GET", "/api/pair", "", key, null));
            Assert.True(usb.IsSerialBlocked("serial-a"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AChangedDeviceIdDoesNotHideTheSerialFromDisconnect()
    {
        const string key = "usb-key-a-0123456789abcdef0123456789abcd";
        var usb = new UsbLink(8767, "unused");
        usb.SetKey("serial-a", key);
        usb.RememberDevice($"Bearer {key}", "phoneA1");
        usb.RememberDevice($"Bearer {key}", "phoneB2"); // the same key, another header
        Assert.Equal(["phoneA1", "phoneB2"], usb.DevicesOf($"Bearer {key}"));
        Assert.True(usb.ForgetDevice("phoneA1"));
        Assert.True(usb.IsSerialBlocked("serial-a"));
        Assert.False(usb.HasKey("serial-a"));
    }

    [Fact]
    public void WhichPhoneASerialBelongsToSurvivesAnAgentRestart()
    {
        var file = Path.Combine(Path.GetTempPath(), $"phonebox-usb-phones-{Guid.NewGuid():N}.json");
        const string key = "usb-key-a-0123456789abcdef0123456789abcd";
        try
        {
            var usb = new UsbLink(8767, "unused");
            usb.UseDevicesFile(file);
            usb.SetKey("serial-a", key);
            usb.RememberDevice($"Bearer {key}", "phoneA1");

            // after a restart adb registers the key before the phone has asked anything: Disconnect still finds it
            var restarted = new UsbLink(8767, "unused");
            restarted.UseDevicesFile(file);
            restarted.SetKey("serial-a", key);
            Assert.True(restarted.ForgetDevice("phoneA1"));
            Assert.True(restarted.IsSerialBlocked("serial-a"));
            Assert.False(restarted.HasKey("serial-a"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void DisconnectBlocksPhoneAndRemovesFromRegistryAndConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), $"phonebox-block-{Guid.NewGuid():N}.json");
        var id = "phone" + Guid.NewGuid().ToString("N")[..12];
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            lan = new { enabled = true, token = "secret-lan-token" },
            phones = new[] { new { id, name = "Desk Phone", pages = new[] { "home" } } },
        }));
        try
        {
            var store = new ConfigStore(path);
            PhoneRegistry.Touch(id, "Pixel 8", "Wi-Fi");
            var usb = new UsbLink(8767, "unused");
            usb.SetKey("serial-a", "usb-key-a-0123456789abcdef0123456789abcd");
            var gate = new RequestGate(8765, [], usb, 8766, store, _ => false, NullLogger.Instance);

            Assert.True(gate.PhoneAllowed(8766, true, "GET", "/api/state", "", "Bearer secret-lan-token", id));
            Assert.True(gate.PhoneAllowed(8767, true, "GET", "/api/state", "", "Bearer usb-key-a-0123456789abcdef0123456789abcd", id));
            Assert.False(gate.PhoneAllowed(8766, true, "GET", "/api/state", "", "Bearer secret-lan-token", null));
            Assert.False(gate.PhoneAllowed(8767, true, "GET", "/api/state", "", "Bearer usb-key-a-0123456789abcdef0123456789abcd", ""));

            var conflict = PhoneAccess.SetBlocked(store, id, blocked: true, expectedVersion: 1, usb: usb);
            Assert.Equal(409, conflict.Status);

            var bad = PhoneAccess.SetBlocked(store, "../bad", blocked: true, usb: usb);
            Assert.Equal(400, bad.Status);

            var disconnected = PhoneAccess.SetBlocked(store, id, blocked: true, usb: usb);
            Assert.Equal(200, disconnected.Status);
            Assert.Contains(id, store.Get().BlockedPhoneIds);
            Assert.DoesNotContain(store.Get().Phones, p => p.Id == id);
            Assert.DoesNotContain(PhoneRegistry.All(), p => p.Id == id);
            // Both credentials are revoked: the old Wi-Fi token is rotated and the USB serial key is forgotten.
            Assert.NotEqual("secret-lan-token", store.Get().Lan.Token);
            Assert.False(usb.HasKey("serial-a"));
            Assert.False(gate.PhoneAllowed(8766, true, "GET", "/api/state", "", "Bearer secret-lan-token", id));
            Assert.False(gate.PhoneAllowed(8766, true, "GET", "/api/state", "", "Bearer secret-lan-token", "newrandomid"));
            Assert.False(gate.PhoneAllowed(8766, true, "GET", "/api/state", "", $"Bearer {store.Get().Lan.Token}", id));
            Assert.False(gate.PhoneAllowed(8767, true, "GET", "/api/state", "", "Bearer usb-key-a-0123456789abcdef0123456789abcd", id));
            Assert.False(gate.PhoneAllowed(8767, true, "GET", "/api/state", "", "Bearer usb-key-a-0123456789abcdef0123456789abcd", "newrandomid"));
            // AdbReverse re-reading the key while blocked cannot re-arm that serial.
            usb.SetKey("serial-a", "usb-key-a-0123456789abcdef0123456789abcd");
            Assert.False(usb.HasKey("serial-a"));

            var allowed = PhoneAccess.SetBlocked(store, id, blocked: false, usb: usb);
            Assert.Equal(200, allowed.Status);
            Assert.DoesNotContain(id, store.Get().BlockedPhoneIds);
            // The old Wi-Fi key stays dead; the phone must re-pair for the new token.
            Assert.False(gate.PhoneAllowed(8766, true, "GET", "/api/state", "", "Bearer secret-lan-token", id));
            Assert.True(gate.PhoneAllowed(8766, true, "GET", "/api/state", "", $"Bearer {store.Get().Lan.Token}", id));
            usb.SetKey("serial-a", "usb-key-a-0123456789abcdef0123456789abcd");
            Assert.True(usb.HasKey("serial-a"));
            Assert.True(gate.PhoneAllowed(8767, true, "GET", "/api/state", "", "Bearer usb-key-a-0123456789abcdef0123456789abcd", id));
        }
        finally
        {
            PhoneRegistry.Remove(id);
            File.Delete(path);
            File.Delete(path + ".bak"); // the save keeps a backup next to the config
        }
    }

    [Fact]
    public void AMalformedBlockedPhoneEntryIsSkippedWithoutLosingTheConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), $"phonebox-block-bad-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{\"blockedPhoneIds\":[\"phone1\",7,null,{\"x\":1},\"phone2\"],\"lan\":{\"enabled\":true,\"token\":\"kept-token\"}}");
        try
        {
            var store = new ConfigStore(path);
            Assert.Equal(["phone1", "phone2"], store.Get().BlockedPhoneIds);
            Assert.Equal("kept-token", store.Get().Lan.Token);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ARegisteredKeyIsGoneAfterItsSerialIsBlockedWhateverTheOrder()
    {
        const string key = "usb-key-a-0123456789abcdef0123456789abcd";
        for (var round = 0; round < 200; round++)
        {
            var usb = new UsbLink(8767, "unused");
            usb.SetKey("serial-a", key);
            usb.RememberDevice($"Bearer {key}", "phoneA1");
            var register = Task.Run(() => usb.SetKey("serial-a", key));
            var block = Task.Run(() => usb.ForgetDevice("phoneA1"));
            Task.WaitAll(register, block);
            Assert.False(usb.HasKey("serial-a"));
            Assert.Equal(UsbLink.Access.Unauthorized, usb.Authorize("GET", "/api/state", "", $"Bearer {key}"));
        }
    }

    [Fact]
    public void APhoneUnpluggedBeforeDisconnectHasItsSerialBlockedAllTheSame()
    {
        const string key = "usb-key-a-0123456789abcdef0123456789abcd";
        var usb = new UsbLink(8767, "unused");
        usb.SetKey("serial-a", key);
        usb.RememberDevice($"Bearer {key}", "phoneA1");
        usb.Retain([]); // unplugged: its key is forgotten
        Assert.True(usb.ForgetDevice("phoneA1"));
        Assert.True(usb.IsSerialBlocked("serial-a"));
        usb.SetKey("serial-a", key); // plugged in again
        Assert.False(usb.HasKey("serial-a"));
    }

    [Fact]
    public void AnUnreadableBlockFileIsLeftAsItIs()
    {
        var file = Path.Combine(Path.GetTempPath(), $"phonebox-blocked-usb-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, "{not json");
            var usb = new UsbLink(8767, "unused");
            usb.UseBlockedFile(file, _ => true);
            Assert.Equal("{not json", File.ReadAllText(file));
            // a later Disconnect does not write over it either, and says its block was not saved
            const string key = "usb-key-a-0123456789abcdef0123456789abcd";
            usb.SetKey("serial-a", key);
            usb.RememberDevice($"Bearer {key}", "phoneA1");
            Assert.False(usb.ForgetDevice("phoneA1"));
            Assert.True(usb.IsSerialBlocked("serial-a"));
            Assert.Equal("{not json", File.ReadAllText(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ADisconnectWhoseUsbBlockCannotBeWrittenSaysSo()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"phonebox-blocked-dir-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // the file's place is taken by a folder: the block holds in memory and the caller learns it was not saved
            var file = Path.Combine(dir, "blocked-usb.json");
            var usb = new UsbLink(8767, "unused");
            usb.UseBlockedFile(file, _ => true);
            Directory.CreateDirectory(file);
            const string key = "usb-key-a-0123456789abcdef0123456789abcd";
            usb.SetKey("serial-a", key);
            usb.RememberDevice($"Bearer {key}", "phoneA1");
            Assert.False(usb.ForgetDevice("phoneA1"));
            Assert.True(usb.IsSerialBlocked("serial-a"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void BlockedUsbSerialsSurviveAnAgentRestartUntilAllowed()
    {
        var file = Path.Combine(Path.GetTempPath(), $"phonebox-blocked-usb-{Guid.NewGuid():N}.json");
        const string key = "usb-key-a-0123456789abcdef0123456789abcd";
        var blockedIds = new HashSet<string> { "phoneA1" };
        try
        {
            var usb = new UsbLink(8767, "unused");
            usb.UseBlockedFile(file, blockedIds.Contains);
            usb.SetKey("serial-a", key);
            usb.RememberDevice($"Bearer {key}", "phoneA1");
            usb.ForgetDevice("phoneA1");
            Assert.True(File.Exists(file));

            // a new agent (restart) reads the file: the serial's key is refused again
            var restarted = new UsbLink(8767, "unused");
            restarted.UseBlockedFile(file, blockedIds.Contains);
            Assert.True(restarted.IsSerialBlocked("serial-a"));
            restarted.SetKey("serial-a", key);
            Assert.False(restarted.HasKey("serial-a"));

            // a phone no longer blocked in the config (edited by hand) is dropped when loading
            blockedIds.Clear();
            var edited = new UsbLink(8767, "unused");
            edited.UseBlockedFile(file, blockedIds.Contains);
            Assert.False(edited.IsSerialBlocked("serial-a"));
            Assert.False(File.Exists(file));

            // Allow clears the saved serial too
            blockedIds.Add("phoneA1");
            File.WriteAllText(file, "{\"serial-a\":\"phoneA1\"}");
            var again = new UsbLink(8767, "unused");
            again.UseBlockedFile(file, blockedIds.Contains);
            again.AllowDevice("phoneA1");
            var afterAllow = new UsbLink(8767, "unused");
            afterAllow.UseBlockedFile(file, blockedIds.Contains);
            afterAllow.SetKey("serial-a", key);
            Assert.True(afterAllow.HasKey("serial-a"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void DisconnectRejectsWhenMaxBlockedPhonesReachedWithoutDroppingPhone()
    {
        var path = Path.Combine(Path.GetTempPath(), $"phonebox-block-cap-{Guid.NewGuid():N}.json");
        var extraId = "extra" + Guid.NewGuid().ToString("N")[..10];
        var blocked = Enumerable.Range(1, AgentConfig.MaxBlockedPhones).Select(i => $"blocked{i}").ToArray();
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            blockedPhoneIds = blocked,
            phones = new[] { new { id = extraId, name = "Keep Me", pages = new[] { "home" } } },
        }));
        try
        {
            var store = new ConfigStore(path);
            PhoneRegistry.Touch(extraId, "Pixel 8", "Wi-Fi");

            // a stale page is told to reload (409) before the cap is judged
            Assert.Equal(409, PhoneAccess.SetBlocked(store, extraId, blocked: true, expectedVersion: 1).Status);
            var rejected = PhoneAccess.SetBlocked(store, extraId, blocked: true);
            Assert.Equal(400, rejected.Status);
            Assert.Equal(AgentConfig.MaxBlockedPhones, store.Get().BlockedPhoneIds.Count);
            Assert.DoesNotContain(extraId, store.Get().BlockedPhoneIds);
            Assert.Contains(store.Get().Phones, p => p.Id == extraId);
            Assert.Contains(PhoneRegistry.All(), p => p.Id == extraId);

            // Re-blocking an already-blocked id still succeeds (removes phone config without exceeding the cap).
            var duplicate = PhoneAccess.SetBlocked(store, blocked[0], blocked: true);
            Assert.Equal(200, duplicate.Status);
            Assert.Equal(AgentConfig.MaxBlockedPhones, store.Get().BlockedPhoneIds.Count);
        }
        finally
        {
            PhoneRegistry.Remove(extraId);
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    [Fact]
    public async Task DisconnectRevokesCredentialsAgainstMissingHeaderNewIdAndApiPair()
    {
        var root = Path.Combine(Path.GetTempPath(), $"phonebox-gate-disconnect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var cfgPath = Path.Combine(root, "config.json");
        const string initialWifiKey = "wifi-key-0123456789abcdef0123456789abcdef";
        const string webhookKey = "hook-key-0123456789abcdef0123456789abcdef";
        const string usbKeyA = "usb-key-a-0123456789abcdef0123456789abcd";
        const string usbKeyB = "usb-key-b-0123456789abcdef0123456789abcd";
        var idA = "phoneA" + Guid.NewGuid().ToString("N")[..8];
        var idB = "phoneB" + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(new
        {
            lan = new { enabled = true, token = initialWifiKey, webhookToken = webhookKey },
        }));

        X509Certificate2? cert = null;
        WebApplication? app = null;
        HttpClient? http = null;
        try
        {
            var store = new ConfigStore(cfgPath);
            cert = Lan.Certificate(root);
            int local = 0, usbPort = 0, wifiPort = 0;
            UsbLink? usb = null;
            for (var attempt = 0; ; attempt++)
            {
                (local, usbPort, wifiPort) = (UsbLink.FreeLoopbackPort(), UsbLink.FreeLoopbackPort(), UsbLink.FreeLoopbackPort());
                if (local == usbPort || local == wifiPort || usbPort == wifiPort) continue;
                var builder = WebApplication.CreateSlimBuilder();
                builder.Logging.ClearProviders();
                builder.WebHost.UseKestrelHttpsConfiguration();
                builder.WebHost.ConfigureKestrel(k =>
                {
                    k.Listen(IPAddress.Loopback, local);
                    k.Listen(IPAddress.Loopback, usbPort, l => l.UseHttps(cert));
                    k.Listen(IPAddress.Loopback, wifiPort, l => l.UseHttps(cert));
                });
                builder.Services.AddSingleton(store);
                var candidate = builder.Build();
                usb = new UsbLink(usbPort, "pin");
                usb.SetKey("serialA", usbKeyA);
                usb.SetKey("serialB", usbKeyB);
                var gate = new RequestGate(local, [$"http://127.0.0.1:{local}"], usb, wifiPort, store, _ => false, NullLogger.Instance);
                candidate.UseRouting();
                candidate.Use(gate.InvokeAsync);
                candidate.MapGet("/api/state", () => Results.Ok(new { ok = true }));
                candidate.MapPost("/api/notify", () => Results.Ok(new { ok = true }));
                candidate.MapGet("/api/pair", (HttpRequest req, ConfigStore cfg) => Program.PairData(req, cfg, gate, usb.Port, cert, wifiPort));
                try { await candidate.StartAsync(); app = candidate; break; }
                catch (IOException) when (attempt < 5) { await candidate.DisposeAsync(); }
            }

            var thumbprint = cert.Thumbprint;
            http = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false,
                SslOptions = { RemoteCertificateValidationCallback = (_, c, _, _) => c is not null && c.GetCertHashString() == thumbprint },
            });

            async Task<HttpResponseMessage> Send(string url, string? bearer, string? deviceHeader, HttpMethod? method = null)
            {
                using var req = new HttpRequestMessage(method ?? HttpMethod.Get, url);
                if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                if (deviceHeader is not null) req.Headers.Add("X-PhoneBox-Device", deviceHeader);
                return await http.SendAsync(req);
            }

            // Missing or malformed X-PhoneBox-Device on phone ports is refused, while local port and webhooks still work.
            using (var r = await Send($"https://127.0.0.1:{wifiPort}/api/state", initialWifiKey, null))
                Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using (var r = await Send($"https://127.0.0.1:{usbPort}/api/state", usbKeyA, null))
                Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using (var r = await Send($"https://127.0.0.1:{usbPort}/api/pair", usbKeyA, null))
                Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using (var r = await Send($"https://127.0.0.1:{wifiPort}/api/state", initialWifiKey, "../bad"))
                Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using (var r = await Send($"http://127.0.0.1:{local}/api/state", null, null))
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            using (var r = await Send($"https://127.0.0.1:{wifiPort}/api/notify", webhookKey, null, HttpMethod.Post))
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);

            // Both phones initially connect and can read /api/pair over USB.
            using (var r = await Send($"https://127.0.0.1:{wifiPort}/api/state", initialWifiKey, idA))
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            using (var r = await Send($"https://127.0.0.1:{usbPort}/api/pair", usbKeyA, idA))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                Assert.Equal(initialWifiKey, doc.RootElement.GetProperty("token").GetString());
            }
            using (var r = await Send($"https://127.0.0.1:{usbPort}/api/pair", usbKeyB, idB))
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);

            // Disconnect phone A: rotates the Wi-Fi key and forgets serialA.
            var res = PhoneAccess.SetBlocked(store, idA, blocked: true, usb: usb);
            Assert.Equal(200, res.Status);
            var rotatedWifiKey = store.Get().Lan.Token!;
            Assert.NotEqual(initialWifiKey, rotatedWifiKey);

            // Phone A cannot get back in with its old Wi-Fi key or USB key, even with a missing or new random device header.
            foreach (var device in new[] { idA, "rand" + Guid.NewGuid().ToString("N")[..8], null })
            {
                using var wifiAttempt = await Send($"https://127.0.0.1:{wifiPort}/api/state", initialWifiKey, device);
                Assert.Equal(HttpStatusCode.Forbidden, wifiAttempt.StatusCode);

                using var usbAttempt = await Send($"https://127.0.0.1:{usbPort}/api/state", usbKeyA, device);
                Assert.NotEqual(HttpStatusCode.OK, usbAttempt.StatusCode);

                using var pairAttempt = await Send($"https://127.0.0.1:{usbPort}/api/pair", usbKeyA, device);
                Assert.NotEqual(HttpStatusCode.OK, pairAttempt.StatusCode);
            }

            // Phone A cannot even use the newly rotated Wi-Fi key with its blocked id.
            using (var r = await Send($"https://127.0.0.1:{wifiPort}/api/state", rotatedWifiKey, idA))
                Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);

            // Phone B over USB was not disconnected and gets the newly rotated Wi-Fi key from /api/pair.
            using (var r = await Send($"https://127.0.0.1:{usbPort}/api/pair", usbKeyB, idB))
            {
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                Assert.Equal(rotatedWifiKey, doc.RootElement.GetProperty("token").GetString());
            }
            using (var r = await Send($"https://127.0.0.1:{wifiPort}/api/state", rotatedWifiKey, idB))
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);

            // Even if a fresh UsbLink sees serialA after a restart, the first blocked /api/pair forgets serialA so a new-id retry fails too.
            usb!.AllowDevice(idA);
            usb.SetKey("serialA", usbKeyA);
            using (var r = await Send($"https://127.0.0.1:{usbPort}/api/pair", usbKeyA, idA))
                Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            using (var r = await Send($"https://127.0.0.1:{usbPort}/api/pair", usbKeyA, "newidAfterRestart"))
                Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }
        finally
        {
            PhoneRegistry.Remove(idA);
            PhoneRegistry.Remove(idB);
            http?.Dispose();
            if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
            cert?.Dispose();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
