using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

public sealed class StateFrameCacheTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void StreamsAskingTogetherShareOneBuildAndAFrameIsAStateBlock()
    {
        long clock = 1000;
        var n = 0;
        var cache = new StateFrameCache(() => new { n = ++n, host = "pc" }, Web, 400, () => clock);
        var a = cache.Get(5);
        clock += 50;
        var b = cache.Get(5);
        Assert.Same(a, b);
        Assert.Equal(1, cache.Builds);
        Assert.Equal("event: state\ndata: {\"n\":1,\"host\":\"pc\"}\n\n", a);
    }

    [Fact]
    public void AnOldFrameOrANewEventForcesARebuild()
    {
        long clock = 1000;
        var n = 0;
        var cache = new StateFrameCache(() => new { n = ++n }, Web, 400, () => clock);
        cache.Get(5);
        clock += 399;
        cache.Get(5);
        Assert.Equal(1, cache.Builds);
        clock += 1; // 400 ms old
        cache.Get(5);
        Assert.Equal(2, cache.Builds);
        cache.Get(6); // an event was emitted: the phone must not get a frame with the older counter
        Assert.Equal(3, cache.Builds);
        cache.Get(6, signal: 1); // something changed (a volume set, a new track): the frame is out of date
        Assert.Equal(4, cache.Builds);
        cache.Get(6, signal: 1);
        Assert.Equal(4, cache.Builds);
    }

    [Fact]
    public void ADefaultFrameIsNotReusedPastAboutAHundredMilliseconds()
    {
        // a frame carries the age of the media position as of when it was built, so a reused one understates it by how
        // long it has waited: that must stay well under the 0.3 s the phone ignores
        long clock = 1000;
        var n = 0;
        var cache = new StateFrameCache(() => new { n = ++n }, Web, clock: () => clock);
        cache.Get(1);
        clock += 99;
        cache.Get(1);
        Assert.Equal(1, cache.Builds);
        clock += 1;
        cache.Get(1);
        Assert.Equal(2, cache.Builds);
    }

    [Fact]
    public async Task ConcurrentStreamsBuildOnce()
    {
        var builds = 0;
        var cache = new StateFrameCache(() => { Interlocked.Increment(ref builds); Thread.Sleep(30); return new { ok = true }; }, Web, 5000);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => cache.Get(1))));
        Assert.Equal(1, builds);
    }

    [Fact]
    public void TheContentLeavesOutOnlyTheSendTime()
    {
        long clock = 1000;
        long ts = 1_700_000_000_000;
        var cache = new StateFrameCache(() => new { update = (object?)null, ts = ts, host = "pc", pc = new { seq = 7 } }, Web, 100, () => clock);
        var (text, content) = cache.GetFrame(1);
        Assert.Contains("\"ts\":1700000000000", text);
        Assert.Equal("event: state\ndata: {\"update\":null,\"host\":\"pc\",\"pc\":{\"seq\":7}}\n\n", content);

        clock += 1000;
        ts += 1000;
        var (later, laterContent) = cache.GetFrame(1);
        Assert.NotEqual(text, later);
        Assert.Equal(content, laterContent); // only the send time moved
    }

    [Fact]
    public void AStreamLeavesOutARepeatedFrameUntilTheKeepalive()
    {
        var gate = new StateFrameGate();
        Assert.True(gate.ShouldSend("a", 0));        // the first frame always goes
        Assert.False(gate.ShouldSend("a", 1000));    // the same as the last one sent
        Assert.False(gate.ShouldSend("a", 1499));
        Assert.True(gate.ShouldSend("a", 1500));     // keepalive: the panel counts the stream live only within 3 s
        Assert.True(gate.ShouldSend("b", 1800));     // anything new goes at once
        Assert.True(gate.ShouldSend("a", 1900));
        Assert.False(gate.ShouldSend("a", 2900));
        Assert.True(gate.ShouldSend("a", 3900));     // with whole-second ticks: every other second
    }

    [Fact]
    public void TheKeepaliveStaysInsideWhatThePanelAndTheAppWaitFor()
    {
        // main.js streaming(): a state within the last 3000 ms; AgentLink.STREAM_READ_TIMEOUT: 8000 ms of silence
        Assert.True(StateFrameGate.KeepaliveMs + 1000 <= 3000); // one tick of lateness still inside the panel's window
    }
}
