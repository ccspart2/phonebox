using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

public sealed partial class BatteryMonitor
{
#if !WINDOWS
    private readonly LinuxReceiverReader _linuxReader = new();
    private volatile IReadOnlyList<DeviceBattery> _linuxDevices = [];
    private Task? _linuxTask;
    internal bool LinuxReceiversEnabled() => config?.Get().Batteries.LinuxReceivers == true;
#endif

    internal sealed class LinuxReceiverReader
    {
        internal enum Model { Vxe, Aula, Cyclone }

        private const string VxeId = "0003:0000373B:00001085";
        private const string AulaId = "0003:00003554:0000FA09";
        private const string CycloneId = "0003:00003537:0000100B";

        internal static Model? Identify(string id, ReadOnlySpan<byte> descriptor) => id switch
        {
            VxeId when descriptor.IndexOf(new byte[] { 6, 2, 255, 9, 2, 161, 1, 133, 8 }) >= 0 => Model.Vxe,
            AulaId when descriptor is [6, 2, 255, 9, 2, 161, 1, 133, 19, ..] => Model.Aula,
            CycloneId when descriptor.IndexOf(new byte[] { 0x85, 0x0f, 9, 0x22 }) >= 0 => Model.Cyclone,
            _ => null
        };

        // Only one scan runs at a time. Key by interface and model, not just by vendor.
        private readonly Dictionary<(string Path, Model Model), (long Until, int Misses)> _retry = new();
        internal void Reset() => _retry.Clear();
        internal bool Due(string path, Model model, long now) =>
            !_retry.TryGetValue((path, model), out var state) || state.Until <= now;

        internal void Record(string path, Model model, long now, bool answered)
        {
            var key = (path, model);
            if (answered) { _retry.Remove(key); return; }
            int misses = Math.Min(4, _retry.GetValueOrDefault(key).Misses + 1);
            _retry[key] = (now + Math.Min(300_000, 60_000 << (misses - 1)), misses);
        }

        internal List<DeviceBattery> Scan(Func<bool> enabled, string root = "/sys/class/hidraw")
        {
            var devices = new List<DeviceBattery>();
            if (!enabled()) return devices;
            var deadline = Environment.TickCount64 + 3000;
            string[] paths;
            try { paths = Directory.GetDirectories(root, "hidraw*"); }
            catch (IOException) { return devices; }
            catch (UnauthorizedAccessException) { return devices; }

            foreach (var key in _retry.Keys.Where(k => !paths.Contains(k.Path)).ToArray())
                _retry.Remove(key);

            // Give untried receivers priority over retries if the previous scan ran out of time.
            foreach (var path in paths.OrderBy(p => _retry.Keys.Any(k => k.Path == p)))
            {
                if (!enabled() || Environment.TickCount64 >= deadline) break;
                try
                {
                    var id = File.ReadLines(path + "/device/uevent").FirstOrDefault(s => s.StartsWith("HID_ID="));
                    if (id == null || id[7..] is not (VxeId or AulaId or CycloneId)) continue;
                    // sysfs advertises a 4096-byte file even when the descriptor is shorter.
                    using var descriptor = File.OpenRead(path + "/device/report_descriptor");
                    var bytes = new byte[4096];
                    int length = descriptor.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                    if (Identify(id[7..], bytes.AsSpan(0, length)) is not Model model ||
                        !Due(path, model, Environment.TickCount64) || !enabled()) continue;
                    using var handle = File.OpenHandle("/dev/" + Path.GetFileName(path), FileMode.Open,
                        FileAccess.ReadWrite, FileShare.ReadWrite);
                    DeviceBattery? battery = null;
                    if (model == Model.Cyclone || Query(handle, model, true, deadline, enabled)?.Level > 0)
                        battery = Query(handle, model, false, deadline, enabled);
                    if (!enabled()) return [];
                    if (battery != null) devices.Add(battery);
                    if (battery != null || Environment.TickCount64 < deadline)
                        Record(path, model, Environment.TickCount64, battery != null);
                }
                catch (IOException) { } // Receiver unplugged during enumeration.
                catch (UnauthorizedAccessException) { } // No local hidraw permission.
            }
            return devices;
        }

        // Status requests only. See Device batteries in docs/GUIDE.md for byte layouts and sources.
        internal static byte[] Request(Model model, bool online)
        {
            var frame = new byte[model switch { Model.Vxe => 17, Model.Aula => 20, _ => 64 }];
            switch (model)
            {
                case Model.Vxe:
                    frame[0] = 8;
                    frame[1] = online ? (byte)3 : (byte)4;
                    frame[^1] = (byte)(0x55 - frame[0] - frame[1]);
                    break;
                case Model.Aula:
                    frame[0] = 0x13;
                    frame[1] = online ? (byte)7 : (byte)0x4a;
                    frame[2] = 1;
                    frame[^1] = (byte)(frame[0] + frame[1] + 1);
                    break;
                case Model.Cyclone when !online:
                    frame[0] = 0x0f;
                    frame[1] = 3;
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(model));
            }
            return frame;
        }

        internal static DeviceBattery? Decode(Model model, bool online, ReadOnlySpan<byte> data)
        {
            int sum = 0;
            foreach (byte b in data) sum += b;
            int level = model switch
            {
                Model.Vxe when data.Length == 17 && data[0] == 8 && data[1] == (online ? 3 : 4)
                    && (sum & 255) == 0x55 => data[6],
                Model.Aula when data.Length == 20 && data[0] == 0x13 && data[1] == (online ? 7 : 0x4a)
                    && data[2] is > 0 and < 128 && data[3] == 0 && (data[4] & 15) is > 0 and <= 14
                    && ((sum - data[^1]) & 255) == data[^1] => data[5],
                Model.Cyclone when !online && data.Length == 64 && data[0] == 0x12
                    && data[35] <= 1 && data[37] == 0 => data[36],
                _ => -1
            };
            if (level < 0 || level > (online ? 1 : 100)) return null;
            return model switch
            {
                Model.Vxe => new("VXE R1", level, "mouse", !online && data[7] != 0 && level < 100),
                Model.Aula => new("AULA F75", level, "keyboard", null),
                _ => new("GameSir Cyclone 2", level, "controller", data[35] == 1)
            };
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PollFd { public int Descriptor; public short Events, Returned; }

        [DllImport("libc")]
        private static extern int poll(ref PollFd fd, nuint count, int timeout);

        [DllImport("libc")]
        private static extern nint read(SafeFileHandle fd, [Out] byte[] data, nuint length);

        [DllImport("libc")]
        private static extern nint write(SafeFileHandle fd, byte[] data, nuint length);

        private static DeviceBattery? Query(SafeFileHandle handle, Model model, bool online, long stop, Func<bool> enabled)
        {
            if (!enabled() || Environment.TickCount64 >= stop) return null;
            var request = Request(model, online);
            if (write(handle, request, (nuint)request.Length) != request.Length) return null;
            var fd = new PollFd { Descriptor = handle.DangerousGetHandle().ToInt32(), Events = 1 };
            var buffer = new byte[128];
            var deadline = Math.Min(stop, Environment.TickCount64 + 500);
            while (true)
            {
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) break;
                if (poll(ref fd, 1, (int)remaining) <= 0 || (fd.Returned & 1) == 0) break;
                int count = (int)read(handle, buffer, (nuint)buffer.Length);
                if (count <= 0) break;
                if (Decode(model, online, buffer.AsSpan(0, count)) is { } reply) return reply;
            }
            return null;
        }
    }
}
