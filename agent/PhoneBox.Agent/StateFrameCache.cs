using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// The "state" frame of the live stream, built and serialized once for every phone that asks within a moment of each
/// other (the streams all wake on the same second, see Program.cs) instead of once per connection. A frame is reused only
/// while it is younger than <paramref name="maxAgeMs"/> AND no panel event was emitted and nothing poked
/// <see cref="StateSignal"/> since it was built: the frame carries the event counter, and a frame older than an event the
/// phone already got would look like an agent restart; a poke means something just changed and the frame is out of date.
/// The lifetime is short on purpose: the media position's age (<see cref="MediaSnapshot.AgeMs"/>) is fixed when the frame is
/// serialized, so a reused frame understates it by how long it has waited. Streams woken together are served within a few
/// milliseconds; 100 ms keeps the error well under the 0.3 s the phone ignores.
/// </summary>
internal sealed class StateFrameCache(Func<object> build, JsonSerializerOptions options, long maxAgeMs = 100, Func<long>? clock = null)
{
    private readonly Func<long> _now = clock ?? (() => Environment.TickCount64);
    private readonly object _gate = new();
    private string? _frame;
    private long _builtAt;
    private long _builtSeq = -1;
    private long _builtSignal = -1;
    public int Builds { get; private set; }

    private string _content = "";

    /// <summary>The ready-to-write SSE block (<c>event: state</c> + data) for the state as of now.</summary>
    public string Get(long eventSeq, long signal = 0) => GetFrame(eventSeq, signal).Text;

    /// <summary>
    /// The frame as of now, with what it says apart from its send time (the top-level <c>ts</c>), so a stream can tell a
    /// frame that only repeats the last one (see <see cref="StateFrameGate"/>).
    /// </summary>
    public (string Text, string Content) GetFrame(long eventSeq, long signal = 0)
    {
        lock (_gate)
        {
            var now = _now();
            if (_frame is null || eventSeq != _builtSeq || signal != _builtSignal || now - _builtAt >= maxAgeMs)
            {
                _frame = $"event: state\ndata: {JsonSerializer.Serialize(build(), options)}\n\n";
                _content = WithoutSendTime(_frame);
                _builtAt = now;
                _builtSeq = eventSeq;
                _builtSignal = signal;
                Builds++;
            }
            return (_frame, _content);
        }
    }

    /// <summary>The frame without its first <c>"ts":&lt;number&gt;</c> and its comma (State() writes the send time near the top).</summary>
    internal static string WithoutSendTime(string frame)
    {
        var at = frame.IndexOf("\"ts\":", StringComparison.Ordinal);
        if (at < 0) return frame;
        var end = at + 5;
        if (end < frame.Length && frame[end] == '-') end++;
        while (end < frame.Length && char.IsAsciiDigit(frame[end])) end++;
        if (end < frame.Length && frame[end] == ',') end++;            // "ts":1,"host"... -> "host"...
        else if (at > 0 && frame[at - 1] == ',') at--;                 // ...,"ts":1} -> ...}
        return string.Concat(frame.AsSpan(0, at), frame.AsSpan(end));
    }
}

/// <summary>
/// Whether one stream sends the state frame it was handed (#1620): not when it says exactly what the last one sent said
/// (its send time aside), unless <paramref name="keepaliveMs"/> have passed since that one. The panel counts its stream as
/// live only while a state came within the last 3 s (main.js streaming(), else it polls /api/state every second), and the
/// app drops a connection that is silent for 8 s (AgentLink.STREAM_READ_TIMEOUT), so the keepalive is a real state frame,
/// due 1.5 s after the last one: with the stream's whole-second ticks a repeated frame still goes every other second, and
/// a tick that comes a little early or late can't stretch the gap toward 3 s. While the computer's readings move every second (CPU, uptime, the sample counter the charts follow)
/// every frame differs and every one is sent, as before.
/// </summary>
internal sealed class StateFrameGate(long keepaliveMs = StateFrameGate.KeepaliveMs)
{
    public const long KeepaliveMs = 1500;
    private string? _lastContent;
    private long _lastSentAt;

    public bool ShouldSend(string content, long now)
    {
        if (_lastContent is not null && string.Equals(content, _lastContent, StringComparison.Ordinal)
            && now - _lastSentAt < keepaliveMs) return false;
        _lastContent = content;
        _lastSentAt = now;
        return true;
    }
}
