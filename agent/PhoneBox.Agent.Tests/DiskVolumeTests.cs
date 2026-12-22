using PhoneBox.Agent;
using Xunit;

/// <summary>Which mounted volumes the System widgets list on Linux and macOS.</summary>
public sealed class DiskVolumeTests
{
    [Theory]
    [InlineData("/", true)]
    [InlineData("/home", true)]
    [InlineData("/media/miki/Games", true)]          // Ubuntu's udisks mounts
    [InlineData("/run/media/ana/Games", true)]       // Fedora, Arch, openSUSE, Bazzite
    [InlineData("/var/home", true)]                  // Fedora Silverblue / Kinoite, Bazzite
    [InlineData("/var/mnt/storage", true)]
    [InlineData("/var/mnt", true)]                   // a disk mounted at /mnt itself (Silverblue: /mnt -> /var/mnt)
    [InlineData("/var/mntx", false)]
    [InlineData("/mnt/data", true)]
    [InlineData("/data", true)]
    [InlineData("/Volumes/External", true)]          // macOS
    [InlineData("/snap/firefox/7423", false)]
    [InlineData("/boot", false)]
    [InlineData("/var/lib/docker", false)]
    [InlineData("/var", false)]
    [InlineData("/run/user/1000", false)]
    [InlineData("/mnt/c", false)]                    // WSL's Windows drive
    [InlineData("/mnt/c/Users", false)]
    [InlineData("/mnt/cache", true)]
    [InlineData("/mnt/c2", true)]
    [InlineData("/mnt/wslg/distro", false)]
    [InlineData("/var/homework", false)]
    [InlineData("", false)]
    public void RealVolumesAreListed(string mount, bool listed) => Assert.Equal(listed, SystemMonitor.ListedVolume(mount));

    [Theory]
    [InlineData(@"C:\", @"C:\", true)]
    [InlineData(@"D:\", @"D:\", true)]                // Windows installed on D:
    [InlineData(@"C:\", @"D:\", false)]
    [InlineData(@"d:\", @"D:\", true)]
    [InlineData("/", "/", true)]
    [InlineData("/home", "/", false)]
    [InlineData(@"C:\", "", false)]                   // the system directory could not be read
    public void TheSystemVolumeIsMarked(string root, string systemRoot, bool system) =>
        Assert.Equal(system, SystemMonitor.IsSystemVolume(root, systemRoot));

    [Theory]
    [InlineData("/mnt/a/data", false, "/mnt/a/data")]
    [InlineData("/mnt/b/data/", false, "/mnt/b/data")] // two mounts, one short label ("data"), two ids
    [InlineData("/Volumes/External", false, "/Volumes/External")]
    [InlineData(@"/Volumes/data\", false, @"/Volumes/data\")] // trailing backslash is a valid character on Unix
    [InlineData("/", false, "/")]
    [InlineData(@"C:\", true, "C:")]
    [InlineData(@"D:\", true, "D:")]
    public void TheIdIsTheFullPathWithoutATrailingSeparator(string path, bool isWindows, string id) =>
        Assert.Equal(id, SystemMonitor.DiskId(path, isWindows));

    [Fact]
    public void OnlyTheSystemVolumeCarriesTheMark()
    {
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        Assert.Equal("""{"name":"D:","usedGb":1,"totalGb":2,"isSystem":true}""", System.Text.Json.JsonSerializer.Serialize(new DiskInfo("D:", 1, 2, true), web));
        Assert.Equal("""{"name":"E:","usedGb":1,"totalGb":2}""", System.Text.Json.JsonSerializer.Serialize(new DiskInfo("E:", 1, 2), web));
    }

    [Fact]
    public void ADiskCarriesItsFullPathAsIdAlongsideTheShortLabel()
    {
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        Assert.Equal("""{"name":"data","usedGb":1,"totalGb":2,"id":"/mnt/a/data"}""",
            System.Text.Json.JsonSerializer.Serialize(new DiskInfo("data", 1, 2, false, "/mnt/a/data"), web));
        Assert.Equal("""{"name":"data","usedGb":1,"totalGb":2,"id":"/mnt/b/data"}""",
            System.Text.Json.JsonSerializer.Serialize(new DiskInfo("data", 1, 2, false, "/mnt/b/data"), web));
    }
}
