using System.Globalization;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// Disconnects and blocks a phone (by its X-PhoneBox-Device id) or allows it to reconnect.
/// </summary>
public static class PhoneAccess
{
    public sealed record Result(int Status, string? Error = null, string? Version = null,
        IReadOnlyList<string>? BlockedPhoneIds = null, IReadOnlyList<PhoneConfig>? Phones = null);

    // Disconnect and Allow run one at a time, config save and USB update together: a Disconnect that saved its block
    // and then paused must not block the USB serial after a later Allow already cleared it.
    private static readonly Lock Gate = new();

    /// <summary>The warning of a Disconnect whose USB block could not be written to disk.</summary>
    public const string UsbBlockNotSaved = "usb-block-not-saved";

    public static Result SetBlocked(ConfigStore cfg, string id, bool blocked, long? expectedVersion = null, UsbLink? usb = null)
    {
        if (!PhoneRegistry.IsValidId(id)) return new(400, "invalid phone id");
        lock (Gate) return SetBlockedLocked(cfg, id, blocked, expectedVersion, usb);
    }

    private static Result SetBlockedLocked(ConfigStore cfg, string id, bool blocked, long? expectedVersion, UsbLink? usb)
    {
        // the config and its version read together; a stale page gets 409 (reload) before any other check, and the
        // save below still catches a write that lands after this read
        var (live, liveVersion) = cfg.GetLive();
        if (expectedVersion is { } expected && expected != liveVersion) return new(409, ConfigStore.Conflict);
        var version = expectedVersion ?? liveVersion;
        var json = JsonSerializer.Serialize(live, ConfigStore.WriteOpts);
        var copy = JsonSerializer.Deserialize<AgentConfig>(json, ConfigStore.WriteOpts) ?? new AgentConfig();
        copy.BlockedPhoneIds ??= [];
        copy.Phones ??= [];
        copy.Lan ??= new();

        if (blocked)
        {
            if (!copy.BlockedPhoneIds.Contains(id, StringComparer.Ordinal))
            {
                if (copy.BlockedPhoneIds.Count >= AgentConfig.MaxBlockedPhones)
                    return new(400, $"too many blocked phones (max {AgentConfig.MaxBlockedPhones})");
                copy.BlockedPhoneIds.Add(id);
            }
            copy.Phones.RemoveAll(p => p.Id == id);
            // Rotate the shared Wi-Fi key so a disconnected phone cannot reconnect by dropping or changing X-PhoneBox-Device.
            copy.Lan.Token = ConfigStore.NewToken();
        }
        else
        {
            copy.BlockedPhoneIds.RemoveAll(x => x == id);
        }

        var err = cfg.Save(JsonSerializer.Serialize(copy, ConfigStore.WriteOpts), version, out var savedVersion);
        if (err == ConfigStore.Conflict) return new(409, err);
        if (err is not null) return new(400, err);

        var durable = true;
        if (blocked)
        {
            PhoneRegistry.Remove(id);
            durable = usb?.ForgetDevice(id) ?? true;
            StateSignal.Poke();
        }
        else
        {
            usb?.AllowDevice(id);
        }

        // the lists of the commit that produced savedVersion, not a later read that another write may have changed
        // the phone is disconnected either way; the page says when its USB key would be accepted again after a restart
        return new(200, durable ? null : UsbBlockNotSaved, savedVersion.ToString(CultureInfo.InvariantCulture), copy.BlockedPhoneIds, copy.Phones);
    }
}
