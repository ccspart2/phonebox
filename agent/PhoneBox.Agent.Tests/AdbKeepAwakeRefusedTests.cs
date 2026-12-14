using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// A phone whose ROM refuses "settings put" from adb (ColorOS, MIUI without the developer option; adb exits 255), against
/// a fake adb that logs its calls, never the real adb or a phone: the keep-awake writes are tried once and then again only
/// after the back-off, instead of starting adb and failing every round, and the other phone still gets them.
/// </summary>
[Collection("adb session")] // SessionEndingTests flips the static session-ending window; this one sets the static clock
public sealed class AdbKeepAwakeRefusedTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-adb-refused-" + Guid.NewGuid().ToString("N"));
    private readonly Func<long> _clock = AdbReverse.Clock;
    private long _now = 1_000_000;

    public AdbKeepAwakeRefusedTests()
    {
        Directory.CreateDirectory(_dir);
        AdbReverse.Clock = () => _now;
    }

    public void Dispose()
    {
        AdbReverse.Clock = _clock;
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string CallLog => Path.Combine(_dir, "calls.log");

    /// <summary>FAKE1 and FAKE2 attached, the app installed; FAKE1 refuses every "settings" command (exit code 255).</summary>
    private string FakeAdb()
    {
        if (OperatingSystem.IsWindows())
        {
            var cmd = Path.Combine(_dir, "adb.cmd");
            File.WriteAllText(cmd, string.Join("\r\n",
                "@echo off",
                ">>\"%~dp0calls.log\" echo %*",
                "if \"%1\"==\"devices\" if exist \"%~dp0unplugged\" (echo List of devices attached& exit /b 0)",
                "if \"%1\"==\"devices\" (echo List of devices attached& echo FAKE1\tdevice& echo FAKE2\tdevice& exit /b 0)",
                "if \"%2\"==\"FAKE1\" if \"%4\"==\"settings\" (exit /b 255)",
                "if \"%3\"==\"reverse\" if \"%4\"==\"--list\" (exit /b 0)",
                "if \"%4\"==\"pm\" (echo package:/data/app/base.apk& exit /b 0)",
                "exit /b 0", ""));
            return cmd;
        }
        var sh = Path.Combine(_dir, "adb");
        File.WriteAllText(sh, string.Join("\n",
            "#!/bin/sh",
            "echo \"$*\" >> \"$(dirname \"$0\")/calls.log\"",
            "if [ \"$1\" = devices ] && [ -f \"$(dirname \"$0\")/unplugged\" ]; then printf 'List of devices attached\\n'; exit 0; fi",
            "if [ \"$1\" = devices ]; then printf 'List of devices attached\\nFAKE1\\tdevice\\nFAKE2\\tdevice\\n'; exit 0; fi",
            "if [ \"$2\" = FAKE1 ] && [ \"$4\" = settings ]; then exit 255; fi",
            "if [ \"$3\" = reverse ] && [ \"$4\" = --list ]; then exit 0; fi",
            "if [ \"$4\" = pm ]; then echo package:/data/app/base.apk; exit 0; fi",
            "exit 0", ""));
        File.SetUnixFileMode(sh, (UnixFileMode)0b111_101_101);
        return sh;
    }

    private string[] Calls()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(CallLog)) return [];
                using var stream = new FileStream(CallLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            }
            catch (IOException) when (attempt < 50) { Thread.Sleep(20); }
        }
    }

    private int FakeOneSettingsCalls() => Calls().Count(c => c.StartsWith("-s FAKE1 shell settings", StringComparison.Ordinal));

    [Fact]
    public async Task RefusedKeepAwakeSettingsAreRetriedOnlyAfterTheBackOff()
    {
        const string awake = "shell settings put global stay_on_while_plugged_in 7";
        var path = Path.Combine(_dir, "config.json");
        var fake = FakeAdb();
        File.WriteAllText(path, JsonSerializer.Serialize(new { adbPath = fake, display = new { homeScreen = false, keepAwake = true, followComputerLock = false } }));
        var store = new ConfigStore(path);
        Assert.Equal(fake, AdbReverse.FindAdb(store.Get().AdbPath)); // never reach the real adb
        using var adb = new AdbReverse(store, NullLogger<AdbReverse>.Instance);
        var ensure = typeof(AdbReverse).GetMethod("Ensure", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Task Pass() => (Task)ensure.Invoke(adb, [CancellationToken.None])!;

        var error = await Record.ExceptionAsync(Pass);
        Assert.True(error is null, $"the round failed: {error?.Message}");
        Assert.Equal(1, FakeOneSettingsCalls());           // tried once, stopped at the first refusal
        Assert.Contains("-s FAKE2 " + awake, Calls());     // the other phone still gets keep-awake

        File.Delete(CallLog);
        _now += 60_000;
        await Pass();
        Assert.Equal(0, FakeOneSettingsCalls());           // a minute later: not asked again

        File.Delete(CallLog);
        _now += AdbReverse.AwakeRetryMs;
        await Pass();
        Assert.Equal(1, FakeOneSettingsCalls());           // after the back-off: asked once more
    }

    [Fact]
    public async Task APhoneThatComesBackIsAskedAgainAtOnce()
    {
        var path = Path.Combine(_dir, "config.json");
        var fake = FakeAdb();
        File.WriteAllText(path, JsonSerializer.Serialize(new { adbPath = fake, display = new { homeScreen = false, keepAwake = true, followComputerLock = false } }));
        var store = new ConfigStore(path);
        Assert.Equal(fake, AdbReverse.FindAdb(store.Get().AdbPath)); // never reach the real adb
        using var adb = new AdbReverse(store, NullLogger<AdbReverse>.Instance);
        var ensure = typeof(AdbReverse).GetMethod("Ensure", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Task Pass() => (Task)ensure.Invoke(adb, [CancellationToken.None])!;

        await Pass();
        Assert.Equal(1, FakeOneSettingsCalls());           // refused once

        var unplugged = Path.Combine(_dir, "unplugged");
        File.WriteAllText(unplugged, "");                  // every phone leaves
        await Pass();
        File.Delete(unplugged);                            // and comes back a minute later
        File.Delete(CallLog);
        _now += 60_000;
        await Pass();
        Assert.Equal(1, FakeOneSettingsCalls());           // asked again at once, not after the back-off
    }
}
