using PhoneBox.Agent;
using Xunit;
using static PhoneBox.Agent.BatteryMonitor;
using static PhoneBox.Agent.BatteryMonitor.LinuxReceiverReader;
using static PhoneBox.Agent.BatteryMonitor.LinuxReceiverReader.Model;

public sealed class LinuxReceiverTests(Xunit.Abstractions.ITestOutputHelper output)
{
    // Fedora USB captures, 373b:1085 and 3554:fa09.
    private const string Mouse = "08040000000219000e28000000000000f8";
    private const string Keyboard = "134a0100026201000000000000000000000000c3";
    // Fedora 45, 3537:100b, XInput over the wireless receiver.
    private const string Wireless = "12818182810f0000000064d7000e00050029005d00462f6b2100000000000000000000005a002f000300000000000000000000000000818182810f0000000000";
    // vdemonchy/cyclone2-linux, 3ea3249, internal/protocol/protocol_test.go,
    // TestParseBatteryRealChargingFrames (XInput cable unplugged and plugged).
    private const string Controller = "12808080800f00000000ec6300feff00000700d200582083ff000000000000000000000064003f250005003a00342500000000000000808080800f0000000000";
    private const string Plugged = "12808080800f0000000092e900fdff00000900c7005a2085ff00000000000000000000016400021b263f00002c1300000000000000007f8080800f0000000000";

    [Fact]
    public void CapturedLevelsAndCableState()
    {
        Assert.Equal(new DeviceBattery("GameSir Cyclone 2", 90, "controller", false), Decode(Cyclone, false, Convert.FromHexString(Wireless)));
        Assert.Equal(new DeviceBattery("VXE R1", 25, "mouse", false), Decode(Vxe, false, Convert.FromHexString(Mouse)));
        Assert.Equal(new DeviceBattery("AULA F75", 98, "keyboard", null), Decode(Aula, false, Convert.FromHexString(Keyboard)));
        Assert.Equal(new DeviceBattery("GameSir Cyclone 2", 100, "controller", false), Decode(Cyclone, false, Convert.FromHexString(Controller)));
        Assert.Equal(new DeviceBattery("GameSir Cyclone 2", 100, "controller", true), Decode(Cyclone, false, Convert.FromHexString(Plugged)));
    }

    [Fact]
    public void RejectMalformedReplies()
    {
        foreach (var (model, hex) in new[] { (Vxe, Mouse), (Aula, Keyboard), (Cyclone, Controller) })
        {
            var data = Convert.FromHexString(hex);
            Assert.Null(Decode(model, false, data[..^1]));
            Assert.Null(Decode(model, false, [.. data, 0]));
            Assert.Null(Decode(model, true, data));
            data[0] ^= 2;
            Assert.Null(Decode(model, false, data));
            data[0] ^= 2;
            if (model == Cyclone)
            {
                foreach (var index in new[] { 35, 36, 37 })
                {
                    data[index] = 255;
                    Assert.Null(Decode(model, false, data));
                    data[index] = Convert.FromHexString(hex)[index];
                }
            }
            else
            {
                data[^1]++;
                Assert.Null(Decode(model, false, data));
            }
        }
    }

    [Fact]
    public void OnlyStatusRequests()
    {
        Assert.Equal(Convert.FromHexString("080300000000000000000000000000004a"), Request(Vxe, true));
        Assert.Equal(Convert.FromHexString("0804000000000000000000000000000049"), Request(Vxe, false));
        Assert.Equal(Convert.FromHexString("130701000000000000000000000000000000001b"), Request(Aula, true));
        Assert.Equal(Convert.FromHexString("134a01000000000000000000000000000000005e"), Request(Aula, false));
        var request = new byte[64];
        request[0] = 15;
        request[1] = 3;
        Assert.Equal(request, Request(Cyclone, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => Request(Cyclone, true));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("null", false)]
    [InlineData("1", false)]
    [InlineData("\"true\"", false)]
    public void OnlyExplicitTrueEnablesQueries(string value, bool expected)
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<BatteriesConfig>(
            $$"""{"LinuxReceivers":{{value}}}""");
        Assert.Equal(expected, settings!.LinuxReceivers);
    }

    [Fact]
    public void DisabledByDefaultAndMissingRootIsHarmless()
    {
        Assert.False(new BatteriesConfig().LinuxReceivers);
        var reader = new LinuxReceiverReader();
        Assert.Empty(reader.Scan(() => false, null!));
        Assert.Empty(reader.Scan(() => true, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));
    }

    [Fact]
    public void BackoffIsPerReceiverAndResetsOnSuccess()
    {
        var reader = new LinuxReceiverReader();
        long now = 0;
        foreach (int minutes in new[] { 1, 2, 4, 5, 5 })
        {
            reader.Record("a", Vxe, now, false);
            Assert.True(reader.Due("b", Vxe, now));
            Assert.True(reader.Due("a", Aula, now));
            now += minutes * 60_000;
            Assert.False(reader.Due("a", Vxe, now - 1));
            Assert.True(reader.Due("a", Vxe, now));
        }
        reader.Record("a", Vxe, now, true);
        reader.Record("a", Vxe, now, false);
        Assert.True(reader.Due("a", Vxe, now + 60_000));
    }

    [Fact]
    public void ConnectedReceivers()
    {
        if (Environment.GetEnvironmentVariable("PHONEBOX_TEST_RECEIVERS") != "1") return;
        var devices = new LinuxReceiverReader().Scan(() => true);
        foreach (var device in devices) output.WriteLine(device.ToString());
        Assert.NotEmpty(devices);
    }
}
