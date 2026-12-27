using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>Sonos in Now playing, against made-up answers in the shape of the speaker's UPnP AVTransport service.</summary>
public sealed class SonosTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
    private const string Host = "192.168.1.40";

    private static string Didl(string inner) =>
        $"""<DIDL-Lite xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:upnp="urn:schemas-upnp-org:metadata-1-0/upnp/" xmlns:r="urn:schemas-rinconnetworks-com:metadata-1-0/" xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/"><item id="-1" parentID="-1" restricted="true">{inner}</item></DIDL-Lite>""";
    private static readonly string Song = Didl("<upnp:albumArtURI>/getaa?s=1&amp;u=x-sonos-spotify%3atrack%3f1</upnp:albumArtURI><dc:title>Rock &amp; Roll</dc:title><dc:creator>The Band</dc:creator><upnp:album>Album</upnp:album>");

    private sealed class Fixture : HttpMessageHandler
    {
        private static int _writes;
        private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-sonos-").FullName;
        public readonly ConfigStore Config;
        public readonly SonosMonitor Monitor;
        public readonly List<string> Calls = [];
        public long Clock = 1_000_000;
        public string State = "PLAYING", Metadata = Song, Uri = "x-sonos-spotify:track", Duration = "0:03:45", Station = "";
        public Func<HttpRequestMessage, HttpResponseMessage?>? Override;
        public IPAddress[] Addresses = [IPAddress.Parse("192.168.1.41"), IPAddress.Parse("192.168.1.42")];
        public readonly List<string> Asked = [];
        public Func<CancellationToken, Task<IPAddress[]>>? Resolve;

        public Fixture()
        {
            Write();
            Config = new ConfigStore(Path.Combine(_dir, "config.json"));
            Monitor = new(Config, NullLogger<SonosMonitor>.Instance, new HttpClient(this, false), (_, ct) => Resolve?.Invoke(ct) ?? Task.FromResult(Addresses), () => Clock);
            Monitor.Want();
        }

        public void Write(bool enabled = true, string host = Host)
        {
            var path = Path.Combine(_dir, "config.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new { sonos = new { enabled, host } }));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(Interlocked.Increment(ref _writes)));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var action = r.Headers.TryGetValues("SOAPACTION", out var a) ? a.Single().Trim('"').Split('#')[1] : null;
            Asked.Add(r.RequestUri!.Host);
            Calls.Add(action ?? r.RequestUri!.AbsoluteUri);
            return Task.FromResult(Override?.Invoke(r) ?? action switch
            {
                null => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg) },
                "GetTransportInfo" => Soap(action, ("CurrentTransportState", State), ("CurrentTransportStatus", "OK"), ("CurrentSpeed", "1")),
                "GetMediaInfo" => Soap(action, ("NrTracks", "1"), ("CurrentURIMetaData", Station)),
                _ => Soap(action, ("Track", "1"), ("TrackDuration", Duration), ("TrackMetaData", Metadata), ("TrackURI", Uri), ("RelTime", "0:01:02"), ("AbsTime", "NOT_IMPLEMENTED")),
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { Monitor.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }
        }
    }

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/xml") };
    private static HttpResponseMessage Soap(string action, params (string Name, string Value)[] values) => Text(
        $"""<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><u:{action}Response xmlns:u="urn:schemas-upnp-org:service:AVTransport:1">{string.Concat(values.Select(v => $"<{v.Name}>{SecurityElement.Escape(v.Value)}</{v.Name}>"))}</u:{action}Response></s:Body></s:Envelope>""");

    [Fact]
    public async Task ASongIsShownWithItsPositionAndCover()
    {
        using var f = new Fixture();
        Assert.Equal(SonosMonitor.PlayingPoll, await f.Monitor.ReadOnce(default));
        var m = f.Monitor.Peek()!;
        Assert.Equal(("Sonos", "Rock & Roll", "The Band", "Album", true, 225_000L), (m.App, m.Title, m.Artist, m.Album, m.Playing, m.DurMs));
        Assert.InRange(m.PosMs, 62_000, 72_000);
        Assert.True(m.ReadOnly);
        Assert.False(m.NotMusic || m.CanSeek);
        Assert.Equal(Jpeg, f.Monitor.Art(m.ArtId)!.Bytes);
        Assert.Equal("image/jpeg", f.Monitor.Art(m.ArtId)!.Mime);
        await f.Monitor.ReadOnce(default);
        // only questions, and the cover once
        Assert.Equal(["GetTransportInfo", "GetPositionInfo", $"http://{Host}:1400/getaa?s=1&u=x-sonos-spotify%3atrack%3f1", "GetTransportInfo", "GetPositionInfo"], f.Calls);
        Assert.Equal(m.ArtId, f.Monitor.Peek()!.ArtId);
    }

    [Theory]
    [InlineData("<dc:title>stream.mp3</dc:title><r:streamContent>One - Two - Three</r:streamContent>", "Two - Three", "One", "Radio X", false)]
    [InlineData("<dc:title>stream.mp3</dc:title><r:streamContent>BR P|TYPE=SNG|TITLE Song|ARTIST Name|ALBUM </r:streamContent>", "Song", "Name", "Radio X", false)]
    [InlineData("<dc:title>stream.mp3</dc:title><r:streamContent>The news</r:streamContent>", "The news", "Radio X", "", true)]
    [InlineData("<dc:title>stream.mp3</dc:title><r:streamContent>RADIO X - News</r:streamContent>", "News", "RADIO X", "Radio X", true)]
    [InlineData("<dc:title>stream.mp3</dc:title><r:streamContent>News - Radio X</r:streamContent>", "Radio X", "News", "Radio X", true)]
    [InlineData("<dc:title>stream.mp3</dc:title><r:streamContent>TYPE=SNG|TITLE |ARTIST Name|ALBUM </r:streamContent>", "Radio X", "Name", "", true)]
    [InlineData("<dc:title>Radio X | News</dc:title><dc:creator>Someone</dc:creator>", "Radio X | News", "Someone", "Radio X", true)]
    [InlineData("<dc:title>Song</dc:title><dc:creator>radio x (live)</dc:creator>", "Song", "radio x (live)", "Radio X", true)]
    [InlineData("<dc:title>Radio Xylophone</dc:title><dc:creator>Someone</dc:creator>", "Radio Xylophone", "Someone", "Radio X", false)]
    [InlineData("<dc:title>stream.mp3</dc:title><r:streamContent>ZPSTR_CONNECTING</r:streamContent>", "Radio X", "", "", true)]
    [InlineData("<dc:title>stream.mp3</dc:title>", "Radio X", "", "", true)]
    public async Task ARadioStationShowsItsSongOrItsName(string item, string title, string artist, string album, bool notMusic)
    {
        using var f = new Fixture { Metadata = Didl(item), Duration = "0:00:00", Uri = "x-rincon-mp3radio://radio.example/stream.mp3", Station = Didl("<dc:title>Radio X</dc:title>") };
        await f.Monitor.ReadOnce(default);
        var m = f.Monitor.Peek()!;
        Assert.Equal((title, artist, album, 0L, notMusic), (m.Title, m.Artist, m.Album, m.DurMs, m.NotMusic));
        // what a lyrics search gets: the song and its artist, the station's name in no field
        var song = MediaSnapshot.AsSong(m);
        Assert.Equal(notMusic, song is null);
        if (song is not null) Assert.Equal((title, artist, ""), (song.Title, song.Artist, song.Album));
    }

    [Fact]
    public async Task PausedIsShownAndStoppedTheTvAndAFollowerAreNot()
    {
        using var f = new Fixture { State = "PAUSED_PLAYBACK" };
        Assert.Equal(SonosMonitor.IdlePoll, await f.Monitor.ReadOnce(default));
        Assert.Equal((false, 62_000L), (f.Monitor.Peek()!.Playing, f.Monitor.Peek()!.PosMs));
        async Task Nothing() { Assert.Equal(SonosMonitor.IdlePoll, await f.Monitor.ReadOnce(default)); Assert.Null(f.Monitor.Peek()); }
        f.State = "STOPPED";
        await Nothing();
        (f.State, f.Uri, f.Metadata) = ("PLAYING", "x-sonos-htastream:RINCON_1:spdif", "NOT_IMPLEMENTED");
        await Nothing();
        (f.Uri, f.Metadata) = ("x-rincon:RINCON_1", Song); // the last song of its own, not the group's
        await Nothing();
    }

    [Theory]
    [InlineData("/getaa?u=1", true)]
    [InlineData("http://192.168.1.40:1400/getaa?u=1", true)]
    [InlineData("https://i.example.com/cover.jpg", false)]
    [InlineData("//i.example.com:1400/cover.jpg", false)]
    [InlineData("http://192.168.1.40:80/x", false)]
    [InlineData("http://192.168.1.41:1400/x", false)]
    [InlineData("http://user@192.168.1.40:1400/x", false)]
    [InlineData("file:///etc/passwd", false)]
    public async Task ACoverIsOnlyReadFromTheSpeakerItself(string address, bool read)
    {
        using var f = new Fixture { Metadata = Didl($"<dc:title>Song</dc:title><upnp:albumArtURI>{address}</upnp:albumArtURI>") };
        await f.Monitor.ReadOnce(default);
        Assert.Equal(read, f.Monitor.Peek()!.ArtId != 0);
        Assert.Equal(read ? 3 : 2, f.Calls.Count);
    }

    [Fact]
    public async Task TheCoverComesFromTheAddressThatSaidWhatPlays()
    {
        using var f = new Fixture();
        f.Write(host: "speaker.local");
        f.Override = r => r.RequestUri!.Host == "192.168.1.41" ? throw new HttpRequestException("another device") : null;
        await f.Monitor.ReadOnce(default);
        Assert.NotEqual(0, f.Monitor.Peek()!.ArtId);
        Assert.Equal(["192.168.1.41", "192.168.1.42", "192.168.1.42", "192.168.1.42"], f.Asked);
        f.Addresses = [IPAddress.Parse("192.168.1.43")]; // the name leads elsewhere now, the speaker still answers
        await f.Monitor.ReadOnce(default);
        Assert.All(f.Asked[1..], h => Assert.Equal("192.168.1.42", h));
        f.Override = r => r.RequestUri!.Host != "192.168.1.43" ? throw new HttpRequestException("gone") : null;
        await f.Monitor.ReadOnce(default);
        await f.Monitor.ReadOnce(default);
        Assert.Equal("192.168.1.43", f.Asked[^1]);
        f.Addresses = [IPAddress.Parse("203.0.113.9")]; // never one outside the local network
        f.Write(host: "elsewhere.local");
        var asked = f.Asked.Count;
        await f.Monitor.ReadOnce(default);
        Assert.Equal(asked, f.Asked.Count);
    }

    [Fact]
    public async Task ACoverThatFailedAtOneAddressIsAskedForAtTheNext()
    {
        using var f = new Fixture { Addresses = [IPAddress.Parse("192.168.1.41")] };
        f.Write(host: "speaker.local");
        f.Override = r => r.Method == HttpMethod.Get ? new(HttpStatusCode.NotFound) : null;
        await f.Monitor.ReadOnce(default);
        Assert.Equal(0, f.Monitor.Peek()!.ArtId);
        f.Override = _ => throw new HttpRequestException("gone");
        await f.Monitor.ReadOnce(default); // one missed answer: the song stays
        (f.Addresses, f.Override) = ([IPAddress.Parse("192.168.1.42")], null);
        await f.Monitor.ReadOnce(default);
        Assert.NotEqual(0, f.Monitor.Peek()!.ArtId);
    }

    [Fact]
    public async Task ANameThatLeadsToAnotherSpeakerIsFollowedWithinAMinute()
    {
        using var f = new Fixture();
        f.Write(host: "speaker.local");
        Task<string[]> Read(long after) => AskedAfter(f, after);
        f.Override = r => r.RequestUri!.Host == "192.168.1.41" ? throw new HttpRequestException("gone") : null;
        Assert.Equal(["192.168.1.41", "192.168.1.42"], await Read(0));
        f.Override = null;
        Assert.Equal(["192.168.1.42"], await Read(61_000)); // still one of the name's: no change to the other one
        f.Addresses = [IPAddress.Parse("192.168.1.43")]; // the old one would still answer
        Assert.Equal(["192.168.1.42"], await Read(59_999));
        Assert.Equal(["192.168.1.43"], await Read(1));
    }

    [Fact]
    public async Task ASpeakerIsStillAskedWhileItsNameCannotBeLookedUp()
    {
        using var f = new Fixture { Addresses = [IPAddress.Parse("192.168.1.41")] };
        f.Write(host: "speaker.local");
        await AskedAfter(f, 0);
        f.Resolve = _ => Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound));
        Assert.Equal(["192.168.1.41"], await AskedAfter(f, 60_000));
        f.Resolve = async ct => { await Task.Delay(Timeout.Infinite, ct); return []; }; // no answer at all
        Assert.Equal(["192.168.1.41"], await AskedAfter(f, 60_000));
        Assert.NotNull(f.Monitor.Peek());
        (f.Resolve, f.Addresses) = (null, [IPAddress.Parse("8.8.8.8")]); // an answer, but not a local one: nothing is asked
        Assert.Empty(await AskedAfter(f, 60_000));
    }

    private static async Task<string[]> AskedAfter(Fixture f, long ms)
    {
        f.Clock += ms;
        f.Monitor.Want();
        f.Asked.Clear();
        await f.Monitor.ReadOnce(default);
        return f.Asked.Distinct().ToArray();
    }

    [Fact]
    public async Task ADocumentTypeOrAnAnswerThatIsTooLargeIsRefused()
    {
        const string bomb = """<!DOCTYPE x [<!ENTITY a "aaaaaaaaaa">]>""";
        Assert.Throws<XmlException>(() => SonosReport.Xml(bomb + "<x>&a;</x>"));
        Assert.Throws<XmlException>(() => SonosReport.ItemOf(bomb + Song, null, 1));
        using var f = new Fixture { Override = _ => Text(bomb + "<x>&a;</x>") };
        Assert.Equal("notSonos", (await f.Monitor.Test(new() { Host = Host }, default)).ErrorKind);
        f.Override = _ => Text("<x>" + new string('a', 300 * 1024) + "</x>");
        Assert.Equal("notSonos", (await f.Monitor.Test(new() { Host = Host }, default)).ErrorKind);
    }

    [Fact]
    public async Task OneMissedAnswerKeepsTheSongTheSecondTakesItOff()
    {
        using var f = new Fixture();
        await f.Monitor.ReadOnce(default);
        f.Override = _ => throw new HttpRequestException("gone");
        Assert.Equal(SonosMonitor.PlayingPoll, await f.Monitor.ReadOnce(default));
        Assert.NotNull(f.Monitor.Peek());
        Assert.Equal(SonosMonitor.FailedPoll, await f.Monitor.ReadOnce(default));
        Assert.Null(f.Monitor.Peek());
    }

    [Theory]
    [InlineData("media", "{}", true, true)]
    [InlineData("lyrics", "{}", true, true)]
    [InlineData("pet", "{}", true, true)]
    [InlineData("pet", """{"reactMusic":false}""", true, false)]
    [InlineData("clock", "{}", true, false)]
    [InlineData("media", "{}", false, false)]
    [InlineData("stack", """{"widgets":[{"id":"a","type":"media","enabled":true}]}""", true, true)]
    public void OnlyAPageWithAWidgetThatShowsTheMediaHasTheSpeakerRead(string type, string options, bool enabled, bool read)
    {
        using var f = new Fixture();
        var path = f.Config.Path;
        File.WriteAllText(path, $$"""{"pages":[{"id":"home","title":"Home","widgets":[]},{"id":"p","title":"P","enabled":{{(enabled ? "true" : "false")}},"widgets":[{"id":"w","type":"{{type}}","x":0,"y":0,"w":4,"h":4,"options":{{options}}}]}]}""");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(1));
        Assert.Equal(read, SonosMonitor.ShownOn(f.Config.Get(), null));
    }

    [Fact]
    public async Task NothingIsShownOnceNobodyLooksOrItIsTurnedOff()
    {
        using var f = new Fixture();
        await f.Monitor.ReadOnce(default);
        f.Clock += SonosMonitor.WantedForMs;
        Assert.Null(f.Monitor.Peek());
        f.Monitor.Want();
        var id = f.Monitor.Peek()!.ArtId;
        f.Write(enabled: false);
        Assert.Null(f.Monitor.Peek());
        Assert.Null(f.Monitor.Art(id));
        var asked = f.Calls.Count;
        await f.Monitor.ReadOnce(default);
        Assert.Equal(asked, f.Calls.Count);
    }

    [Fact]
    public async Task TheTestSaysWhatIsWrong()
    {
        using var f = new Fixture { State = "STOPPED" };
        Assert.Equal(new SonosTestResult(true, null), await f.Monitor.Test(new() { Host = Host }, default));
        f.Uri = "x-rincon:RINCON_1";
        Assert.Equal("follower", (await f.Monitor.Test(new() { Host = Host }, default)).ErrorKind);
        f.Override = _ => new(HttpStatusCode.NotFound);
        Assert.Equal("notSonos", (await f.Monitor.Test(new() { Host = Host }, default)).ErrorKind);
        f.Override = _ => throw new HttpRequestException("refused");
        Assert.Equal("unreachable", (await f.Monitor.Test(new() { Host = Host }, default)).ErrorKind);
        Assert.Equal("config", (await f.Monitor.Test(new() { Host = "203.0.113.5" }, default)).ErrorKind);
        using var outside = new SonosMonitor(f.Config, NullLogger<SonosMonitor>.Instance, KlipperMonitor.NewClient((_, _) => Task.FromResult(new[] { IPAddress.Parse("203.0.113.5") })), (_, _) => Task.FromResult<IPAddress[]>([]));
        Assert.Equal("config", (await outside.Test(new() { Host = "sonos.example.test" }, default)).ErrorKind);
    }

    [Fact]
    public void ThePlayerThatPlaysComesBeforeOneThatIsPaused()
    {
        static MediaSnapshot M(string app, bool playing) => new(app, "t", "", "", playing, 0, 0, 0, false);
        Assert.Equal("Sonos", ControlDeck.FirstPlaying(M("Kodi", false), M("Sonos", true))!.App);
        Assert.Equal("Kodi", ControlDeck.FirstPlaying(M("Kodi", true), M("Sonos", true))!.App);
        Assert.Equal("Sonos", ControlDeck.FirstPlaying(null, M("Sonos", false))!.App);
        Assert.Null(ControlDeck.FirstPlaying(null, null));
    }

    [Fact]
    public void AWrongAddressIsRefusedOnSaveAndThePhoneNeverGetsOne()
    {
        Assert.NotNull(SonosConfig.Invalid(new() { Host = "http://192.168.1.40" }, new()));
        Assert.NotNull(SonosConfig.Invalid(new() { Host = "8.8.8.8" }, new()));
        Assert.Null(SonosConfig.Invalid(new() { Host = "8.8.8.8" }, new() { Host = "8.8.8.8" })); // a stored one does not block other settings
        Assert.Null(SonosConfig.Invalid(new() { Host = "sonos-kitchen.local" }, new()));
        using var f = new Fixture();
        Assert.DoesNotContain(Host, JsonSerializer.Serialize(f.Config.Get().ToPublic()));
        Assert.False(Lan.AllowedOverLan(new PathString("/api/sonos/test")));
    }
}
