using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PhoneBox.Agent;

/// <summary>The answer to Settings › Sonos › Test: whether a speaker that can be shown answers there, or the kind of failure.</summary>
public sealed record SonosTestResult(bool Ok, string? ErrorKind);

/// <summary>Turns a speaker's answers into what Now playing shows. Pure, so the tests feed it saved answers.</summary>
internal static class SonosReport
{
    private const int MaxText = 300;
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/", Upnp = "urn:schemas-upnp-org:metadata-1-0/upnp/", R = "urn:schemas-rinconnetworks-com:metadata-1-0/";

    /// <summary>A track or a radio station. <paramref name="Radio"/>: no length, and the position is not the song's.</summary>
    internal sealed record Item(string Title, string Artist, string Album, string? Picture, bool Radio);

    /// <summary>XML from the network: no DTD, nothing looked up elsewhere.</summary>
    internal static XElement Xml(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XElement.Load(reader);
    }

    /// <summary>The values of one call's answer by name; null when it is not that answer.</summary>
    internal static Dictionary<string, string>? Answer(string soap, string action)
    {
        var body = Xml(soap).Descendants().FirstOrDefault(e => e.Name.LocalName == action + "Response");
        return body?.Elements().GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value);
    }

    /// <summary>A speaker that follows another one in a group plays what that one says, and does not know what it is.</summary>
    internal static bool Follows(string? trackUri) => trackUri?.StartsWith("x-rincon:", StringComparison.Ordinal) == true;

    /// <summary>What <paramref name="metadata"/> (DIDL-Lite) says is playing; null for a TV or a line in, which say nothing.</summary>
    internal static Item? ItemOf(string? metadata, string? trackUri, long durMs)
    {
        if (Didl(metadata) is not { } item) return null;
        string title = Text(item, Dc + "title"), artist = Text(item, Dc + "creator"), album = Text(item, Upnp + "album"), stream = Text(item, R + "streamContent");
        var radio = durMs == 0;
        if (radio && stream.StartsWith("ZPSTR_", StringComparison.Ordinal)) stream = ""; // still connecting
        if (radio && stream.Contains("TYPE=SNG|", StringComparison.Ordinal))
        {
            // "TYPE=SNG|TITLE Song|ARTIST Name|ALBUM Record"
            string Tag(string name) => stream.Split('|').FirstOrDefault(p => p.StartsWith(name + " ", StringComparison.Ordinal)) is { } p ? p[(name.Length + 1)..].Trim() : "";
            (title, artist, album) = (Tag("TITLE"), Tag("ARTIST"), Tag("ALBUM"));
        }
        else if (radio && stream.IndexOf(" - ", StringComparison.Ordinal) is > 0 and var at) (artist, title) = (stream[..at].Trim(), stream[(at + 3)..].Trim());
        else if (radio && stream.Length > 0) title = stream;
        else if (radio && trackUri is not null && Uri.UnescapeDataString(trackUri).Contains(title, StringComparison.Ordinal)) title = ""; // a stream's file name is no title
        return new(title, artist, album, Text(item, Upnp + "albumArtURI", 4096) is { Length: > 0 } picture ? picture : null, radio);
    }

    /// <summary>The station's name, from the metadata of what was put on.</summary>
    internal static string Station(string? metadata) => Didl(metadata) is { } item ? Text(item, Dc + "title") : "";

    /// <summary>"0:03:45" (or with a fraction) in milliseconds; 0 for anything else, such as NOT_IMPLEMENTED.</summary>
    internal static long Millis(string? time) =>
        TimeSpan.TryParseExact(time?.Split('.')[0], @"h\:mm\:ss", CultureInfo.InvariantCulture, out var t) ? (long)t.TotalMilliseconds : 0;

    /// <summary>Only on the speaker itself, whatever address the picture has: a streaming service's own is not asked for.</summary>
    internal static Uri? Picture(Uri speaker, string? address) =>
        address is not null && Uri.TryCreate(speaker, address, out var u) && u.Scheme == speaker.Scheme && u.Port == speaker.Port
            && string.Equals(u.Host, speaker.Host, StringComparison.OrdinalIgnoreCase) && u.UserInfo.Length == 0 ? u : null;

    private static XElement? Didl(string? metadata) =>
        string.IsNullOrWhiteSpace(metadata) || metadata == "NOT_IMPLEMENTED" ? null : Xml(metadata).Elements().FirstOrDefault(e => e.Name.LocalName == "item");
    private static string Text(XElement item, XName name, int max = MaxText) => JellyfinMonitor.Clean(item.Element(name)?.Value, max) ?? "";
}

/// <summary>
/// What a Sonos speaker plays, as another player of Now playing (#2555): title, artist, position, length and cover, read over
/// the UPnP interface it has on the local network. It only reads: the buttons of Now playing do not reach the speaker. It is
/// asked only while a widget that shows the media is on a screen (<see cref="Want"/>), as <see cref="KodiMonitor"/>.
/// </summary>
public sealed class SonosMonitor : BackgroundService
{
    internal const string App = "Sonos";
    internal const long WantedForMs = 15_000;
    internal const int FirstArtId = 1_500_000_000; // above Kodi's: GET /api/art tells the pictures apart by the id
    private const int MaxXml = 256 * 1024, MaxArt = 5 * 1024 * 1024;
    internal static readonly TimeSpan PlayingPoll = TimeSpan.FromSeconds(2), IdlePoll = TimeSpan.FromSeconds(5), FailedPoll = TimeSpan.FromSeconds(15);

    private sealed class SonosException(string kind) : Exception(kind) { public string Kind { get; } = kind; }
    private sealed record Reading(Uri Speaker, MediaSnapshot Media);
    private sealed record Cover(Uri Speaker, string Key, AlbumArt? Art, int Id);

    private readonly ConfigStore _config;
    private readonly ILogger<SonosMonitor> _log;
    private readonly HttpClient _http;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly Func<long> _now;
    private readonly TimeSpan _limit;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile Reading? _last;
    private volatile Cover? _cover;
    private (Uri Speaker, Uri At, long Since)? _peer; // the address that answered for a speaker entered by name
    private const long PeerForMs = 60_000; // then the name is looked up again: it may lead to another speaker by now
    private long _wanted = long.MinValue / 2;
    private int _artId = FirstArtId, _failures;

    public SonosMonitor(ConfigStore config, ILogger<SonosMonitor> log) : this(config, log, KlipperMonitor.NewClient(Dns.GetHostAddressesAsync), Dns.GetHostAddressesAsync) { }

    internal SonosMonitor(ConfigStore config, ILogger<SonosMonitor> log, HttpClient http, Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<long>? now = null, TimeSpan? limit = null)
    {
        _config = config;
        _log = log;
        _http = http; // local addresses only, no redirects, no proxy, no cookies
        _resolve = resolve;
        _now = now ?? (() => Environment.TickCount64);
        _limit = limit ?? TimeSpan.FromSeconds(5);
    }

    private Uri? Current() => _config.Get().Sonos is { Enabled: true } c ? SonosConfig.Speaker(c) : null;
    private bool Wanted => _now() - Interlocked.Read(ref _wanted) < WantedForMs;

    /// <summary>Whether a page this phone shows has a widget that shows the media: Now playing, Synced lyrics, or a pet that dances to it.</summary>
    internal static bool ShownOn(AgentConfig c, string? deviceId) =>
        PanelWidgets.OnPagesOf(c, deviceId, "media").Any() || PanelWidgets.OnPagesOf(c, deviceId, "lyrics").Any()
        || PanelWidgets.OnPagesOf(c, deviceId, "pet").Any(w => w.Bool("reactMusic") != false);

    /// <summary>A widget that shows the media asks (GET /api/media): the speaker is read while that goes on.</summary>
    public void Want()
    {
        var before = Interlocked.Exchange(ref _wanted, _now());
        if (_now() - before < WantedForMs) return;
        try { _wake.Release(); } catch (SemaphoreFullException) { } // already waking
    }

    /// <summary>The last reading, carried forward to now; null while this is off, nothing plays or nobody looks. Never waits.</summary>
    public MediaSnapshot? Peek()
    {
        if (_last is not { } last || !Wanted || Current() != last.Speaker) return null;
        var m = last.Media;
        if (!m.Playing) return m;
        var stamp = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(m.SampledAt, stamp).TotalMilliseconds;
        return m with { PosMs = MediaTimeline.AdvancePositionMs(m.PosMs, elapsed, true, m.PlaybackRate, m.DurMs), SampledAt = stamp };
    }

    /// <summary>The cover with this id, if it is the one shown now.</summary>
    public AlbumArt? Art(int id) => _cover is { Art: { } art } c && c.Id == id && c.Speaker == Current() ? art : null;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!Wanted) { Show(null); await _wake.WaitAsync(ct); continue; }
                await _wake.WaitAsync(await ReadOnce(ct), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { _last = null; _cover = null; }
    }

    private void Show(Reading? next)
    {
        var before = _last;
        _last = next;
        if (next is null) _cover = null;
        if (StateSignal.MediaChanged(before?.Media, next?.Media)) StateSignal.Poke();
    }

    /// <summary>One reading; how long to wait for the next one.</summary>
    internal async Task<TimeSpan> ReadOnce(CancellationToken ct)
    {
        if (Current() is not { } speaker) { Show(null); return IdlePoll; }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_limit);
        try
        {
            var read = await ReadSpeaker(speaker, limit.Token);
            if (_failures > 1) _log.LogInformation("sonos: answers again");
            _failures = 0;
            if (Current() != speaker) return TimeSpan.Zero; // changed meanwhile: not shown, read again with the new address
            if (read is not var (at, picture, media)) { Show(null); return IdlePoll; }
            var key = $"{at}\n{picture}\n{media.Title}"; // of this address: the next one is asked for its own
            var known = _cover is { } c && c.Speaker == speaker && c.Key == key ? c : null;
            Show(new(speaker, media with { ArtId = known is { Art: not null } ? known.Id : 0 }));
            if (known is null)
            {
                var art = SonosReport.Picture(at, picture) is { } cover ? await ReadArt(cover, ct) : null;
                if (Current() != speaker) return TimeSpan.Zero;
                _cover = new(speaker, key, art, ++_artId); // a cover that can't be read is not asked for again for this track
                if (art is not null) Show(new(speaker, media with { ArtId = _artId }));
            }
            return media.Playing ? PlayingPoll : IdlePoll;
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception e)
        {
            _peer = null; // it may have another address by now
            // one missed answer does not take the song off the panel
            if (++_failures == 1) return PlayingPoll;
            if (_failures == 2) _log.LogInformation("sonos: {Kind}", KindOf(e)); // never the address
            Show(null);
            return FailedPoll;
        }
    }

    /// <summary>
    /// Asks <paramref name="speaker"/> and says at which address it answered. A name can lead to several devices: everything
    /// after this, the cover too, goes to the one that said what plays.
    /// </summary>
    private async Task<(Uri At, Dictionary<string, string> Answer)> First(Uri speaker, string action, CancellationToken ct)
    {
        if (IPAddress.TryParse(speaker.DnsSafeHost, out _)) return (speaker, await Call(speaker, action, ct));
        var known = _peer is { } p && p.Speaker == speaker ? p : default;
        if (known.At is not null && _now() - known.Since < PeerForMs) return (known.At, await Call(known.At, action, ct));
        List<IPAddress> addresses;
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (known.At is not null) lookup.CancelAfter(TimeSpan.FromSeconds(2)); // leaves time to ask the known address
        try { addresses = await KlipperMonitor.LocalAddressesAsync(speaker.DnsSafeHost, _resolve, lookup.Token); }
        catch (Exception e) when (known.At is not null && !ct.IsCancellationRequested && (e is SocketException or OperationCanceledException))
        {
            // no answer about the name (one that leads outside the local network is refused): the speaker may still be where
            // it was, and the name is tried again in a minute
            var answer = await Call(known.At!, action, ct);
            _peer = (speaker, known.At!, _now());
            return (known.At!, answer);
        }
        // the one that answered before comes first, as long as the name still leads to it
        var all = addresses.Select(a => new UriBuilder(speaker) { Host = a.ToString() }.Uri).OrderByDescending(a => a == known.At).ToList();
        for (var i = 0; ; i++)
        {
            var at = all[i];
            try
            {
                var answer = await Call(at, action, ct);
                _peer = (speaker, at, _now());
                return (at, answer);
            }
            catch (Exception e) when (i < all.Count - 1 && (e is HttpRequestException or SonosException) && !ct.IsCancellationRequested) { }
        }
    }

    private async Task<(Uri At, string? Picture, MediaSnapshot Media)?> ReadSpeaker(Uri speaker, CancellationToken ct)
    {
        var (at, transport) = await First(speaker, "GetTransportInfo", ct);
        var state = transport.GetValueOrDefault("CurrentTransportState");
        if (state is not ("PLAYING" or "TRANSITIONING" or "PAUSED_PLAYBACK")) return null;
        var position = await Call(at, "GetPositionInfo", ct);
        var sampledAt = Stopwatch.GetTimestamp();
        var uri = position.GetValueOrDefault("TrackURI");
        var durMs = SonosReport.Millis(position.GetValueOrDefault("TrackDuration"));
        if (SonosReport.Follows(uri) || SonosReport.ItemOf(position.GetValueOrDefault("TrackMetaData"), uri, durMs) is not { } item) return null;
        string title = item.Title, artist = item.Artist, album = item.Album;
        bool notMusic = false, albumIsStation = false;
        if (item.Radio)
        {
            var station = SonosReport.Station((await Call(at, "GetMediaInfo", ct)).GetValueOrDefault("CurrentURIMetaData"));
            // a programme, an artist alone, or the station's own name (some send "Station - News"), is no song to look up
            notMusic = title.Length == 0 || artist.Length == 0 || Names(artist, station) || Names(title, station);
            if (title.Length == 0) title = station;
            else if (artist.Length == 0) artist = station;
            else if (album.Length == 0) (album, albumIsStation) = (station, true);
        }
        if (title.Length == 0) return null;
        if (artist == title) artist = "";
        return (at, item.Picture, new MediaSnapshot(App, title, artist, album, state != "PAUSED_PLAYBACK", SonosReport.Millis(position.GetValueOrDefault("RelTime")), durMs, 0, false)
        {
            SampledAt = sampledAt, ReadOnly = true, NotMusic = notMusic, AlbumIsStation = albumIsStation,
        });
    }

    /// <summary>The station's name, alone or as one part of a line such as "Radio X | News" or "Radio X (live)".</summary>
    private static bool Names(string text, string station) => station.Length > 0
        && text.Split(["|", "•", "·", "/", ":", "(", ")", "[", "]", " - ", " – ", " — "], StringSplitOptions.TrimEntries)
            .Append(text).Any(part => string.Equals(part, station, StringComparison.OrdinalIgnoreCase));

    private async Task<AlbumArt?> ReadArt(Uri at, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); // its own: a slow cover is no missed answer
        limit.CancelAfter(_limit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, at);
            var data = await Send(request, MaxArt, limit.Token);
            return KodiMonitor.PictureType(data) is { } type ? new AlbumArt(data, type) : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Settings › Sonos › Test: the speaker typed on the page.</summary>
    internal async Task<SonosTestResult> Test(SonosConfig? sent, CancellationToken ct)
    {
        if (SonosConfig.Speaker(sent) is not { } speaker) return new(false, "config");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_limit);
        try { return SonosReport.Follows((await Call(speaker, "GetPositionInfo", limit.Token)).GetValueOrDefault("TrackURI")) ? new(false, "follower") : new(true, null); }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception e) { return new(false, KindOf(e)); }
    }

    private static string KindOf(Exception e) => e switch
    {
        SonosException s => s.Kind,
        XmlException => "notSonos",
        _ when e is KlipperMonitor.NotLocalException || e.InnerException is KlipperMonitor.NotLocalException => "config",
        _ => "unreachable",
    };

    /// <summary>One of the speaker's questions about what it plays. The three asked here change nothing.</summary>
    private async Task<Dictionary<string, string>> Call(Uri speaker, string action, CancellationToken ct)
    {
        const string service = "urn:schemas-upnp-org:service:AVTransport:1";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(speaker, "MediaRenderer/AVTransport/Control"));
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{service}#{action}\"");
        request.Content = new StringContent($"""
            <?xml version="1.0" encoding="utf-8"?>
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:{action} xmlns:u="{service}"><InstanceID>0</InstanceID></u:{action}></s:Body></s:Envelope>
            """, Encoding.UTF8, "text/xml");
        return SonosReport.Answer(Encoding.UTF8.GetString(await Send(request, MaxXml, ct)).TrimStart('\uFEFF'), action) ?? throw new SonosException("notSonos");
    }

    private async Task<byte[]> Send(HttpRequestMessage request, int max, CancellationToken ct)
    {
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > max) throw new SonosException("notSonos");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        for (int read; (read = await stream.ReadAsync(chunk, ct)) > 0;)
        {
            if (buffer.Length + read > max) throw new SonosException("notSonos");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    public override void Dispose() { base.Dispose(); _http.Dispose(); }
}
