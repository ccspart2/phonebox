using System.Net;
using System.Text.Json.Serialization;

namespace PhoneBox.Agent;

/// <summary>
/// The Sonos speaker whose playback Now playing shows too (Settings › Now playing, #2555). Off by default. The address stays
/// on this computer: it is not in <see cref="AgentConfig.ToPublic"/> or the log.
/// </summary>
public sealed class SonosConfig
{
    internal const int Port = 1400; // every Sonos speaker answers there; it cannot be changed on the speaker

    /// <summary>Only <c>true</c> turns it on; any other value a hand edit leaves turns it off.</summary>
    [JsonConverter(typeof(OptInBoolJsonConverter))]
    public bool Enabled { get; set; }
    /// <summary>The speaker's name or address on the local network; in a group, the one that leads it.</summary>
    public string? Host { get; set; }

    /// <summary>The speaker as a base for relative calls; null unless the host is a name or a local address.</summary>
    internal static Uri? Speaker(SonosConfig? c)
    {
        if (MqttConfig.CleanHost(c?.Host) is not { } host || KlipperConfig.IsPublicLiteral(host)) return null;
        var v6 = IPAddress.TryParse(host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        return Uri.TryCreate($"http://{(v6 ? $"[{host}]" : host)}:{Port}/", UriKind.Absolute, out var u) ? u : null;
    }

    /// <summary>
    /// What is wrong with a typed address, for the save to refuse; null when it is usable or empty. One that is stored
    /// already (a hand edit) is refused only when this is turned on, so it does not block saving other settings.
    /// </summary>
    internal static string? Invalid(SonosConfig? c, SonosConfig stored) =>
        Trimmed(c?.Host) is { } host && (host != Trimmed(stored.Host) || (c!.Enabled && !stored.Enabled)) && Speaker(c) is null
            ? "The Sonos address must be the name or the address of a speaker on your local network, without http://" : null;

    /// <summary>Trims only: an address a hand edit got wrong stays to be corrected, and is never used (see <see cref="Speaker"/>).</summary>
    internal static SonosConfig Normalized(SonosConfig? c)
    {
        c ??= new();
        c.Host = Trimmed(c.Host);
        return c;
    }

    private static string? Trimmed(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
