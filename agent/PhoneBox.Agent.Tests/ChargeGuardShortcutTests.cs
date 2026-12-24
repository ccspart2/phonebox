using PhoneBox.Agent;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>Battery care with two shortcuts: keys that act on this computer never count as a power switch (#2289).</summary>
[Collection("Shortcut lock hooks")] // LockComputer is static
public sealed class ChargeGuardShortcutTests
{
    [Fact]
    public async Task ALockKeyPickedAsPowerOffNeverLocksTheComputer()
    {
        var before = Shortcuts.LockComputer;
        var locks = 0;
        Shortcuts.LockComputer = () => locks++;
        try
        {
            await using var f = new ChargeRecoveryFixture(gateOff: false);
            f.ConfigureShortcuts("""[{"id":"lock","label":"Lock","cmd":"builtin:lock"}]""", on: "lock", off: "lock");
            foreach (var action in new[] { "off", "on" })
                Assert.Contains("'Lock' acts on this computer", await f.Guard.Switch(f.Settings, action));
            Assert.Equal(0, locks);
        }
        finally { Shortcuts.LockComputer = before; }
    }

    [Theory]
    [InlineData("builtin:lock", null, true)]
    [InlineData(" Builtin:Monitor-Off ", null, true)]
    [InlineData("builtin:screens", null, true)]
    [InlineData("plug.exe", "builtin:mute", true, true)]
    [InlineData("plug.exe", "builtin:mute", false, false)] // not an on / off key: the leftover off command never runs
    [InlineData("uhubctl", null, false)]
    [InlineData("builtin:macro", null, false)] // its steps may switch a plug
    [InlineData("https://plug.local/off", "https://plug.local/on", false, true)]
    public void OnlyKeysForTheComputerItselfAreRefused(string cmd, string? offCmd, bool refused, bool toggle = false) =>
        Assert.Equal(refused, ChargeGuard.ActsOnComputer(new Shortcut { Cmd = cmd, OffCmd = offCmd, Toggle = toggle }));
}
