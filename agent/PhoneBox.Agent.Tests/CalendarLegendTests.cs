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
        using var server = TestPorts.Listen();
        var url = server.Prefixes.Single();
        var day = DateTime.UtcNow.Date.AddDays(1);
        string Feed(string title) => "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:" + title + $"\r\nDTSTART:{day:yyyyMMdd}T090000Z\r\nDTEND:{day:yyyyMMdd}T100000Z\r\nSUMMARY:" + title + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        var loop = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await server.GetContextAsync(); } catch { return; }
                var path = ctx.Request.Url!.AbsolutePath.Trim('/');
                if (path == "down") ctx.Response.StatusCode = 503;
                else await ctx.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Feed(path)));
                ctx.Response.Close();
            }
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
        var monitor = new CalendarMonitor(cfg, NullLogger<CalendarMonitor>.Instance);
        var refresh = typeof(CalendarMonitor).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var sources = cfg.Get().Calendars.Where(c => !string.IsNullOrWhiteSpace(c.Url)).ToList();
        await (Task)refresh.Invoke(monitor, [sources, CancellationToken.None])!;
        server.Close(); // not Stop(): Stop() then Dispose() re-binds the port on macOS and can hit "Address already in use"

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
