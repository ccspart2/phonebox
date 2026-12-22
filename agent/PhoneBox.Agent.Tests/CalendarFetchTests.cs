using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>Calendar addresses are fetched as the feeds are: no redirect into this computer, a size cap, http(s) only.</summary>
public sealed class CalendarFetchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-calendar-fetch-" + Guid.NewGuid().ToString("N"));
    public CalendarFetchTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private CalendarMonitor Monitor(HttpMessageHandler? handler = null) =>
        new(new ConfigStore(Path.Combine(_dir, "config.json")), NullLogger<CalendarMonitor>.Instance) { Handler = handler };

    private const string Ics = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n";

    [Theory]
    [InlineData("webcal://calendar.example/a.ics", "https://calendar.example/a.ics")]
    [InlineData("WEBCALS://calendar.example/a.ics", "https://calendar.example/a.ics")]
    [InlineData(" https://calendar.example/a.ics ", "https://calendar.example/a.ics")]
    [InlineData("http://192.168.1.5/cal.ics", "http://192.168.1.5/cal.ics")]
    [InlineData("ftp://calendar.example/a.ics", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("feed://calendar.example/a.ics", null)]
    [InlineData("https://user:secret@calendar.example/a.ics", null)]
    [InlineData("webcal://user@calendar.example/a.ics", null)]
    [InlineData("calendar.example/a.ics", null)]
    [InlineData("", null)]
    public void OnlyWebAndWebcalAddressesWithoutUserInfo(string configured, string? expected) =>
        Assert.Equal(expected, CalendarMonitor.FetchAddress(configured));

    [Fact]
    public async Task ARedirectToTheAgentIsRefusedBeforeAnyRequest()
    {
        var handler = new FeedHttpTests.Fake(req => req.RequestUri!.Host == "calendar.example"
            ? FeedHttpTests.Redirect("http://127.0.0.1:8765/api/settings")
            : new HttpResponseMessage(HttpStatusCode.OK));
        using var monitor = Monitor(handler);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => monitor.FetchAsync("webcal://calendar.example/a.ics", CancellationToken.None));
        Assert.Contains("refused", ex.Message);
        Assert.Single(handler.Seen);
    }

    [Fact]
    public async Task TheRealHandlerNeverConnectsToThisComputer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var monitor = Monitor();
        await Assert.ThrowsAsync<HttpRequestException>(() => monitor.FetchAsync($"http://127.0.0.1:{port}/a.ics", CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => monitor.FetchAsync($"http://localhost:{port}/a.ics", CancellationToken.None));
        Assert.False(listener.Pending()); // nothing reached the socket
    }

    [Fact]
    public async Task ACalendarMayBeLargerThanAFeedButNotUnbounded()
    {
        // between the feed cap and the calendar cap: taken
        var body = Ics + new string('X', FeedHttp.MaxBytes + 1024);
        using (var monitor = Monitor(new FeedHttpTests.Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/calendar") })))
            Assert.Equal(body.Length, (await monitor.FetchAsync("https://calendar.example/a.ics", CancellationToken.None)).Length);
        // over it, without a Content-Length: the cap holds while reading
        var big = new byte[CalendarMonitor.MaxBytes + 1];
        using var over = Monitor(new FeedHttpTests.Fake(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(big)) }));
        await Assert.ThrowsAsync<HttpRequestException>(() => over.FetchAsync("https://calendar.example/a.ics", CancellationToken.None));
    }

    [Fact]
    public async Task EachRequestCarriesOneUserAgent()
    {
        var agents = new List<string>();
        var handler = new FeedHttpTests.Fake(req =>
        {
            lock (agents) agents.Add(req.Headers.UserAgent.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Ics, Encoding.UTF8, "text/calendar") };
        });
        using var monitor = Monitor(handler);
        for (var i = 0; i < 3; i++) Assert.Equal(Ics, await monitor.FetchAsync("https://calendar.example/a.ics", CancellationToken.None));
        Assert.Equal(3, agents.Count);
        Assert.All(agents, a => Assert.Equal($"PhoneBox/{AppPaths.Version}", a)); // never one more "PhoneBox" per run
    }
}
