using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class CopilotUiTests
{
    private static string Resource(string name)
    {
        using var stream = typeof(AgentConfig).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void SettingsBindsTheThreeCopilotSwitchesAndIndependentWslRule()
    {
        var html = Resource("settings.html");
        Assert.Contains("data-bind=\"copilot.sessions\"", html);
        Assert.Contains("data-bind=\"copilot.watchWsl\"", html);
        Assert.Contains("data-bind=\"copilot.shareSessionTitles\"", html);
        Assert.Contains("if (typeof cfg.copilot.sessions !== 'boolean') cfg.copilot.sessions = false;", html);
        Assert.Contains("if (typeof cfg.copilot.watchWsl !== 'boolean') cfg.copilot.watchWsl = false;", html);
        Assert.Contains("if (typeof cfg.copilot.shareSessionTitles !== 'boolean') cfg.copilot.shareSessionTitles = false;", html);
        Assert.Contains("$('copilotWatchWslOption').hidden = osName !== 'windows'", html);
        Assert.Contains("../panel/locale-zz-copilot.js", html);
        Assert.Contains("locale-zz-copilot.js", Resource("www/index.html"));
    }

    [Fact]
    public void ConfigDefaultsOffAndMalformedSectionOrValuesDoNotBreakLoad()
    {
        var defaults = new AgentConfig().Copilot;
        Assert.False(defaults.Sessions);
        Assert.False(defaults.WatchWsl);
        Assert.False(defaults.ShareSessionTitles);

        var dir = Path.Combine(Path.GetTempPath(), "copilot-config-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """{"port":8765,"copilot":{"sessions":"yes","watchWsl":1,"shareSessionTitles":null}}""");
            var cfg = new ConfigStore(path).Get();
            Assert.Equal(8765, cfg.Port);
            Assert.False(cfg.Copilot.Sessions);
            Assert.False(cfg.Copilot.WatchWsl);
            Assert.False(cfg.Copilot.ShareSessionTitles);

            File.WriteAllText(path, """{"port":8765,"copilot":null}""");
            cfg = new ConfigStore(path).Get();
            Assert.Equal(8765, cfg.Port);
            Assert.False(cfg.Copilot.Sessions);

            File.WriteAllText(path, """{"port":8765,"copilot":"oops"}""");
            cfg = new ConfigStore(path).Get();
            Assert.Equal(8765, cfg.Port);
            Assert.False(cfg.Copilot.WatchWsl);

            File.WriteAllText(path, """{"port":8765,"copilot":{"watchWsl":true}}""");
            cfg = new ConfigStore(path).Get();
            Assert.False(cfg.Copilot.Sessions);
            Assert.True(cfg.Copilot.WatchWsl);
            Assert.False(cfg.Copilot.ShareSessionTitles);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("config.default.json")]
    [InlineData("config.default.linux.json")]
    [InlineData("config.default.macos.json")]
    public void AllDefaultConfigsCarryTheOffCopilotSection(string name) =>
        Assert.Contains("\"copilot\": { \"sessions\": false, \"watchWsl\": false, \"shareSessionTitles\": false }", Resource(name));

    [Fact]
    public void LocaleProvidesEveryCopilotSessionKeyInEveryLanguage()
    {
        var js = Resource("www/locale-zz-copilot.js");
        var start = js.IndexOf("{\n", js.IndexOf("pbNightMerge", StringComparison.Ordinal), StringComparison.Ordinal);
        var end = js.LastIndexOf("}));", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        using var doc = JsonDocument.Parse(js[start..(end + 1)]);
        var keys = new[] { "s.copilot.title", "s.copilot.hint", "s.copilot.sessions", "s.copilot.watchWsl", "s.copilot.shareSessionTitles" };
        foreach (var language in doc.RootElement.EnumerateObject())
        {
            var strings = language.Value.GetProperty("strings");
            foreach (var key in keys) Assert.False(string.IsNullOrWhiteSpace(strings.GetProperty(key).GetString()), $"{language.Name}:{key}");
        }
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("en").GetProperty("strings").GetProperty("s.quotas.copilotHint").GetString()));
    }
}
