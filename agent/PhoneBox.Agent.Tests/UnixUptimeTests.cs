using System.Text.RegularExpressions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The uptime on the panel is the time since the computer started, as uptime(1) shows it. The runtime's tick
/// count stops while a Mac sleeps or a Linux machine is suspended, and a laptop then showed days instead of weeks.</summary>
public sealed class UnixUptimeTests
{
    [Theory]
    [InlineData("351735.47 234388.90\n", 351735L)]
    [InlineData("0.04 0.00\n", 0L)]
    [InlineData("5184000.99 1.00", 5184000L)]
    public void LinuxUptimeIsTheFirstFigure(string text, long seconds) => Assert.Equal(seconds, UnixSystem.ParseLinuxUptime(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("up 3 days")]
    [InlineData("-5.00 1.00")]
    [InlineData("NaN 1.00")]
    public void AnUnreadableLinuxUptimeIsNothing(string? text) => Assert.Null(UnixSystem.ParseLinuxUptime(text));

    [Fact]
    public void MacUptimeCountsFromTheBootTime()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // no comparison with Environment.TickCount64: it reads another clock, which on a CI virtual machine was once
        // ahead of CLOCK_MONOTONIC, so only the boot time is the contract
        var uptime = UnixSystem.UptimeSeconds();
        // "{ sec = 1700000000, usec = 123456 } Tue Nov 14 22:13:20 2023": what uptime(1) counts from
        var boot = Regex.Match(Sh.Run("sysctl", "-n", "kern.boottime") ?? "", @"sec = (\d+)");
        Assert.True(boot.Success);
        var sinceBoot = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(boot.Groups[1].Value);
        Assert.InRange(uptime, sinceBoot - 5, sinceBoot + 5);
    }
}
