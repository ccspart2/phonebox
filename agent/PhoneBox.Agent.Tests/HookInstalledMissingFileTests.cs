using PhoneBox.Agent;
using Xunit;

/// <summary>A hook asked about every few seconds (WorkBuddy's, for the work feed) for a tool that is not installed.</summary>
public sealed class HookInstalledMissingFileTests
{
    [Fact]
    public void AMissingSettingsFileOrFolderIsNotInstalled()
    {
        var dir = Path.Combine(Path.GetTempPath(), "phonebox-hook-missing-" + Guid.NewGuid().ToString("N"));
        Assert.False(ClaudeHook.Installed(Path.Combine(dir, "settings.json")));                  // no folder
        Directory.CreateDirectory(dir);
        try { Assert.False(ClaudeHook.Installed(Path.Combine(dir, "settings.json"))); }         // folder, no file
        finally { Directory.Delete(dir, true); }
    }
}
