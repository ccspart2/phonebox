using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The calendar list the panel's legend shows (CalendarSnapshot.Calendars) and the colour of a calendar without one.</summary>
public sealed class CalendarLegendTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-callegend-" + Guid.NewGuid().ToString("N"));
    public CalendarLegendTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private ConfigStore Config(object cfg)
    {
        var path = Path.Combine(_dir, $"config-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(cfg));
        return new ConfigStore(path);
    }

    [Fact]
    public async Task EveryCalendarIsListedInItsOrderWithTheColourItsEventsCarry()
    {
        const string url = "https://calendar.example/";
        var day = DateTime.UtcNow.Date.AddDays(1);
        string Feed(string title) => "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:" + title + $"\r\nDTSTART:{day:yyyyMMdd}T090000Z\r\nDTEND:{day:yyyyMMdd}T100000Z\r\nSUMMARY:" + title + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        // the feeds are served by a fake handler: the real fetch refuses this computer's own addresses
        var handler = new PhoneBox.Agent.Tests.FeedHttpTests.Fake(req =>
        {
            var path = req.RequestUri!.AbsolutePath.Trim('/');
            return path == "down"
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Feed(path)) };
        });

        var cfg = Config(new
        {
            calendars = new object[]
            {
                new { name = " Work ", url = url + "work", color = "#123456" },
                new { name = "Home", url = url + "home" },       // no colour picked: the second of the palette
                new { name = "", url = "" },                     // an empty row in Settings is skipped
                new { name = "Family", url = url + "down" },     // a feed that fails is still in the legend
            },
        });
        using var monitor = new CalendarMonitor(cfg, NullLogger<CalendarMonitor>.Instance) { Handler = handler };
        var refresh = typeof(CalendarMonitor).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var sources = cfg.Get().Calendars.Where(c => !string.IsNullOrWhiteSpace(c.Url)).ToList();
        await (Task)refresh.Invoke(monitor, [sources, CancellationToken.None])!;

        var snap = monitor.Snapshot();
        Assert.Equal(
            [new CalendarInfo("Work", "#123456"), new CalendarInfo("Home", CalendarMonitor.Palette[1]), new CalendarInfo("Family", CalendarMonitor.Palette[2])],
            snap.Calendars);
        Assert.Equal(("Work", "#123456"), snap.Events.Where(e => e.Title == "work").Select(e => (e.Calendar, e.Color)).Single());
        Assert.Equal(("Home", CalendarMonitor.Palette[1]), snap.Events.Where(e => e.Title == "home").Select(e => (e.Calendar, e.Color)).Single());
        Assert.Single(snap.Errors);

        // the phone gets names and colours only, never the feeds' addresses
        var json = JsonSerializer.Serialize(snap, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"calendars\":[{\"name\":\"Work\",\"color\":\"#123456\"}", json);
        Assert.DoesNotContain(url, json);
    }
}
