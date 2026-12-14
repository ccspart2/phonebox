using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

public sealed partial class SystemMonitor
{
    // MIB_IF_TABLE2's row array is 8-byte aligned after its ULONG count. The
    // MIB_IF_ROW2 offsets are for 64-bit Windows, as in the per-row flag lookup.
    private const int IfTable2FirstRowOffset = 8;
    private const int IfRow2GuidOffset = 12, IfRow2AliasOffset = 28, IfRow2DescriptionOffset = 542;
    private const int IfRow2TypeOffset = 1128, IfRow2OperStatusOffset = 1156;
    private const int IfRow2InOctetsOffset = 1208, IfRow2OutOctetsOffset = 1280;

    private static IfFlags IfFlagsOf(byte flags) =>
        new(Hardware: (flags & 1) != 0, Filter: (flags & 2) != 0, Connector: (flags & 4) != 0);

    private static Dictionary<string, (long Rx, long Tx)>? WindowsNetBytes(IReadOnlyList<string> chosen)
    {
        if (IntPtr.Size != 8) return null;
        // One table read avoids rebuilding every interface's IP properties just
        // to sample the link counters. It also sees adapter changes each tick.
        try
        {
            if (GetIfTable2(out var table) != 0 || table == IntPtr.Zero) return null;
            try { return ReadWindowsNetBytes(table, chosen); }
            finally { FreeMibTable(table); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    internal static Dictionary<string, (long Rx, long Tx)> ReadWindowsNetBytes(IntPtr table, IReadOnlyList<string> chosen)
    {
        var counters = new Dictionary<string, (long Rx, long Tx)>(StringComparer.OrdinalIgnoreCase);
        var count = Marshal.ReadInt32(table);
        var row = table + IfTable2FirstRowOffset;
        for (var i = 0; i < count; i++, row += IfRow2Size)
        {
            if (Marshal.ReadInt32(row, IfRow2OperStatusOffset) != (int)OperationalStatus.Up) continue;
            var flags = IfFlagsOf(Marshal.ReadByte(row, IfRow2FlagsOffset));
            if (flags.Filter) continue;
            var type = (NetworkInterfaceType)Marshal.ReadInt32(row, IfRow2TypeOffset);
            var name = Marshal.PtrToStringUni(row + IfRow2AliasOffset) ?? "";
            var description = Marshal.PtrToStringUni(row + IfRow2DescriptionOffset) ?? "";
            if (!Counted(name, description, type, chosen, flags, unixNames: false)) continue;
            var id = Marshal.PtrToStructure<Guid>(row + IfRow2GuidOffset).ToString("B").ToUpperInvariant();
            counters[id] = (Marshal.ReadInt64(row, IfRow2InOctetsOffset), Marshal.ReadInt64(row, IfRow2OutOctetsOffset));
        }
        return counters;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetIfTable2(out IntPtr table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr memory);
}
