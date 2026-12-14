using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Mac's SMC temperatures are read every 2 s only while something can show or use them, every 30 s otherwise:
/// each reading is a dozen calls into the kernel.</summary>
public sealed class TempDemandTests
{
    private static AgentConfig Config(string widgets, bool pageEnabled = true, string rules = "[]") =>
        JsonSerializer.Deserialize<AgentConfig>($$"""
            {"pages":[{"id":"p","enabled":{{(pageEnabled ? "true" : "false")}},"widgets":{{widgets}}}],"rules":{{rules}}}
            """, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    [Theory]
    [InlineData("""[{"type":"stat","options":{"metric":"cpu"}}]""", true)]      // the CPU line's subtitle shows the temperature
    [InlineData("""[{"type":"chart","options":{"metrics":["cputemp"]}}]""", true)]
    [InlineData("""[{"type":"gauge"}]""", true)]
    [InlineData("""[{"type":"meters"}]""", true)]
    [InlineData("""[{"type":"gpu"}]""", true)]
    [InlineData("""[{"type":"pet"}]""", true)]
    [InlineData("""[{"type":"html"}]""", true)]                                // Custom HTML gets the whole state
    [InlineData("""[{"type":"stack","options":{"widgets":[{"type":"stat"}]}}]""", true)]
    [InlineData("""[{"type":"clock"},{"type":"media"},{"type":"forecast"}]""", false)]
    [InlineData("""[{"type":"quotas"},{"type":"sessions"},{"type":"shortcuts"}]""", false)]
    [InlineData("[]", false)]
    public void WidgetsThatCanShowATemperatureWantIt(string widgets, bool wanted) =>
        Assert.Equal(wanted, SystemMonitor.TempWanted(Config(widgets)));

    [Fact]
    public void AWidgetOnADisabledPageWantsNothing() =>
        Assert.False(SystemMonitor.TempWanted(Config("""[{"type":"stat"}]""", pageEnabled: false)));

    [Fact]
    public void AnEnabledCpuTemperatureRuleWantsIt() =>
        Assert.True(SystemMonitor.TempWanted(Config("[]", rules: """[{"id":"r","enabled":true,"when":"cpu-temp-above","value":80}]""")));

    [Fact]
    public void ADisabledCpuTemperatureRuleWantsNothing() =>
        Assert.False(SystemMonitor.TempWanted(Config("[]", rules: """[{"id":"r","enabled":false,"when":"cpu-temp-above","value":80}]""")));
}
