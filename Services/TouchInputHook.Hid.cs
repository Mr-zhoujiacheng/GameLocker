using System.Runtime.InteropServices;

namespace GameLocker.Services;

internal static partial class TouchInputHook
{
    private const ushort UsagePageDesktop = 0x01;
    private const ushort UsagePageDigitizer = 0x0D;
    private const ushort UsageTouchScreen = 0x04;
    private const ushort UsageFinger = 0x22;
    private const ushort UsageTipSwitch = 0x42;
    private const ushort UsageConfidence = 0x47;
    private const ushort UsageContactId = 0x51;
    private const ushort UsageContactCount = 0x54;
    private const ushort UsageX = 0x30;
    private const ushort UsageY = 0x31;
    private const int HidpSuccess = 0x00110000;
    private const uint RidiPreparsedData = 0x20000005;
    private const uint RidiDeviceName = 0x20000007;
    private const int MaxContacts = 256;

    // Real IDs are unsigned 32-bit HID values. Synthetic IDs for older devices are disjoint.
    private readonly record struct Contact(long Id, bool Tip, double? X, double? Y, bool Confident = true);
    private sealed record ContactSlot(HidButtonCaps? TipButton, HidValueCaps? TipValue,
        HidButtonCaps? ConfidenceButton, HidValueCaps? ConfidenceValue, HidValueCaps? Id,
        HidValueCaps X, HidValueCaps Y)
    {
        public ushort Collection => TipButton?.Collection ?? TipValue!.Value.Collection;
    }

    private sealed record ReportLayout(HidValueCaps? ContactCount, ContactSlot[] Slots);

    private sealed class TouchDevice(IntPtr preparsed, HidCaps caps, Dictionary<byte, ReportLayout> reports,
        uint usageCapacity, int valueArrayBytes) : IDisposable
    {
        private readonly ushort[] _usages = new ushort[usageCapacity];
        private readonly byte[] _valueArray = new byte[valueArrayBytes];
        public readonly List<Contact> ReportContacts = new();
        public readonly List<Contact> Frame = new();
        public readonly HashSet<long> ActiveContacts = new();
        public int ExpectedContacts;
        public long FrameStarted;
        public bool MappingResolved;
        public DisplayRoute? Route;

        public bool TryReadReport(IntPtr report, uint size, out int? contactCount, out bool snapshot)
        {
            contactCount = null;
            snapshot = false;
            ReportContacts.Clear();
            if (size != caps.InputLength) throw new InvalidDataException("Invalid HID report length");
            if (!reports.TryGetValue(Marshal.ReadByte(report), out var layout)) return false;

            if (layout.ContactCount is { } countField)
            {
                if (!TryReadValue(countField, report, size, out var count) || count is < 0 or > MaxContacts)
                    throw new InvalidDataException("Invalid HID contact count");
                contactCount = (int)count;
            }

            snapshot = reports.Count == 1 && layout.Slots.Length > 1;
            foreach (var slot in layout.Slots)
            {
                var tip = ReadFlag(slot.TipButton, slot.TipValue, UsageTipSwitch, report, size);
                var confident = ReadFlag(slot.ConfidenceButton, slot.ConfidenceValue, UsageConfidence, report, size);

                long id;
                if (slot.Id is { } idField)
                {
                    if (!TryReadValue(idField, report, size, out id)
                        || (idField.HasNull && (id < idField.LogicalMin || id > idField.LogicalMax)))
                    {
                        // Keep the slot position for the contact-count boundary, even when it is padding.
                        ReportContacts.Add(new Contact(long.MinValue, tip, null, null));
                        continue;
                    }
                    id = unchecked((uint)id);
                }
                else
                {
                    id = -1L - ((long)slot.X.ReportId << 16) - slot.Collection;
                }

                ReportContacts.Add(new Contact(id, tip,
                    ReadAxis(slot.X, report, size, tip), ReadAxis(slot.Y, report, size, tip), confident));
            }
            return true;
        }

        private bool ReadFlag(HidButtonCaps? button, HidValueCaps? field, ushort usage, IntPtr report, uint size)
        {
            if (button is { } cap)
            {
                var length = (uint)_usages.Length;
                if (HidP_GetUsages(0, cap.Page, cap.Collection, _usages, ref length, preparsed,
                        report, size) != HidpSuccess || length > _usages.Length)
                    throw new InvalidDataException($"Unable to read HID button 0x{usage:X}");
                return Array.IndexOf(_usages, usage, 0, (int)length) >= 0;
            }
            if (field is null) return true; // Optional Confidence was omitted from the descriptor.
            if (!TryReadValue(field.Value, report, size, out var value))
                throw new InvalidDataException($"Unable to read HID flag 0x{usage:X}");
            return value != 0;
        }

        private double? ReadAxis(HidValueCaps axis, IntPtr report, uint size, bool tip)
        {
            if (!TryReadValue(axis, report, size, out var value)) return null;
            if ((!tip || axis.HasNull) && (value < axis.LogicalMin || value > axis.LogicalMax)) return null;
            return Math.Clamp((value - axis.LogicalMin) / (double)((long)axis.LogicalMax - axis.LogicalMin), 0, 1);
        }

        private bool TryReadValue(HidValueCaps field, IntPtr report, uint size, out long value)
        {
            value = 0;
            uint raw;
            if (field.ArrayBytes > 0)
            {
                // For a T/C coordinate array, its first member is the actual touch point T.
                if (HidP_GetUsageValueArray(0, field.Page, field.Collection, field.UsageMin, _valueArray,
                        (ushort)field.ArrayBytes, preparsed, report, size) != HidpSuccess) return false;
                raw = 0;
                for (var i = 0; i < (field.BitSize + 7) / 8; i++) raw |= (uint)_valueArray[i] << (8 * i);
            }
            else if (HidP_GetUsageValue(0, field.Page, field.Collection, field.UsageMin, out raw,
                         preparsed, report, size) != HidpSuccess) return false;

            if (field.BitSize < 32) raw &= (1u << field.BitSize) - 1;
            value = field.LogicalMin < 0 && (raw & (1u << (field.BitSize - 1))) != 0
                ? (long)raw - (1L << field.BitSize)
                : raw;
            return true;
        }

        public void Dispose() => Marshal.FreeHGlobal(preparsed);
    }

    private static TouchDevice? LoadDevice(IntPtr handle)
    {
        uint size = 0;
        if (GetRawInputDeviceInfo(handle, RidiPreparsedData, IntPtr.Zero, ref size) != 0 || size is 0 or > 1_048_576)
            return null;
        var pp = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputDeviceInfo(handle, RidiPreparsedData, pp, ref size) is 0 or uint.MaxValue
                || HidP_GetCaps(pp, out var caps) != HidpSuccess || caps.Page != UsagePageDigitizer
                || caps.Usage != UsageTouchScreen || caps.InputLength == 0 || caps.InputValues == 0)
                return null;

            var valueCount = caps.InputValues;
            var values = new HidValueCaps[valueCount];
            if (HidP_GetValueCaps(0, values, ref valueCount, pp) != HidpSuccess) return null;
            var buttonCount = caps.InputButtons;
            var buttons = new HidButtonCaps[buttonCount];
            if (buttonCount != 0 && HidP_GetButtonCaps(0, buttons, ref buttonCount, pp) != HidpSuccess) return null;

            uint nodeCount = caps.LinkNodes;
            var nodes = new HidLinkNode[nodeCount];
            if (nodeCount != 0 && HidP_GetLinkCollectionNodes(nodes, ref nodeCount, pp) != HidpSuccess) return null;
            int Finger(ushort collection)
            {
                for (var depth = 0; collection != 0 && collection < nodeCount && depth < nodeCount; depth++)
                {
                    var node = nodes[collection];
                    if (node.Page == UsagePageDigitizer && node.Usage == UsageFinger) return collection;
                    collection = node.Parent;
                }
                return -1;
            }

            var fields = values.Take(valueCount).Where(v => !v.Alias && v.BitSize is > 0 and <= 32
                && v.ArrayBytes <= caps.InputLength).ToArray();
            var tipButtons = buttons.Take(buttonCount).Where(b => !b.Alias && b.Page == UsagePageDigitizer
                && b.Contains(UsageTipSwitch)).ToArray();
            var tipValues = fields.Where(v => v.Page == UsagePageDigitizer && v.Contains(UsageTipSwitch)).ToArray();
            var reports = new Dictionary<byte, ReportLayout>();
            foreach (var reportId in tipButtons.Select(b => b.ReportId).Concat(tipValues.Select(v => v.ReportId)).Distinct())
            {
                var reportFields = fields.Where(v => v.ReportId == reportId).ToArray();
                var buttonByCollection = tipButtons.Where(b => b.ReportId == reportId).ToLookup(b => b.Collection);
                var valueByCollection = tipValues.Where(v => v.ReportId == reportId).ToLookup(v => v.Collection);
                var collections = buttonByCollection.Select(g => g.Key).Concat(valueByCollection.Select(g => g.Key))
                    .Distinct().Order().ToArray();

                HidValueCaps? Find(ushort page, ushort usage, ushort collection, bool axis = false)
                {
                    var finger = Finger(collection);
                    HidValueCaps? best = null;
                    var bestRank = int.MaxValue;
                    foreach (var cap in reportFields)
                    {
                        if (cap.Page != page || !cap.Contains(usage)
                            || (axis && (!cap.Absolute || cap.LogicalMax <= cap.LogicalMin))) continue;
                        var rank = cap.Collection == collection ? 0
                            : finger >= 0 && Finger(cap.Collection) == finger ? 1
                            : collections.Length == 1 ? 2 : int.MaxValue;
                        if (rank >= bestRank) continue;
                        best = cap.ForUsage(usage);
                        bestRank = rank;
                    }
                    return best;
                }

                var slots = new List<ContactSlot>();
                foreach (var collection in collections)
                {
                    if (Find(UsagePageDesktop, UsageX, collection, true) is not { } x
                        || Find(UsagePageDesktop, UsageY, collection, true) is not { } y) continue;
                    var button = buttonByCollection[collection].Select(b => (HidButtonCaps?)b).FirstOrDefault();
                    var tipValue = valueByCollection[collection].Select(v => (HidValueCaps?)v.ForUsage(UsageTipSwitch))
                        .FirstOrDefault();
                    var finger = Finger(collection);
                    var confidence = buttons.Take(buttonCount).Where(b => !b.Alias && b.ReportId == reportId
                            && b.Page == UsagePageDigitizer && b.Contains(UsageConfidence)
                            && (b.Collection == collection || (finger >= 0 && Finger(b.Collection) == finger)))
                        .OrderBy(b => b.Collection == collection ? 0 : 1).Select(b => (HidButtonCaps?)b).FirstOrDefault();
                    var confidenceValue = Find(UsagePageDigitizer, UsageConfidence, collection);
                    slots.Add(new ContactSlot(button, tipValue, confidence, confidenceValue,
                        Find(UsagePageDigitizer, UsageContactId, collection), x, y));
                }

                if (slots.Count > 0)
                {
                    var count = reportFields.Where(v => v.Page == UsagePageDigitizer && v.Contains(UsageContactCount))
                        .OrderBy(v => v.Collection).Select(v => (HidValueCaps?)v.ForUsage(UsageContactCount)).FirstOrDefault();
                    // Keep the descriptor's collection order. Contact Count excludes trailing padding slots.
                    if (slots.Count == collections.Length) reports.Add(reportId, new ReportLayout(count, slots.ToArray()));
                }
            }
            if (reports.Count == 0) return null;

            var usesButtons = reports.Values.Any(layout => layout.Slots.Any(slot =>
                slot.TipButton.HasValue || slot.ConfidenceButton.HasValue));
            var usageCapacity = usesButtons ? HidP_MaxUsageListLength(0, UsagePageDigitizer, pp) : 0;
            if (usesButtons && usageCapacity is 0 or > 65_535) return null;
            var result = new TouchDevice(pp, caps, reports, usageCapacity, fields.Max(v => v.ArrayBytes));
            pp = IntPtr.Zero;
            return result;
        }
        finally
        {
            if (pp != IntPtr.Zero) Marshal.FreeHGlobal(pp);
        }
    }

    // Native offsets are from hidpi.h. Reserved/union fields remain opaque.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort Page;
        [FieldOffset(4)] public ushort InputLength;
        [FieldOffset(44)] public ushort LinkNodes;
        [FieldOffset(46)] public ushort InputButtons;
        [FieldOffset(48)] public ushort InputValues;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct HidButtonCaps
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] private byte _alias;
        [FieldOffset(6)] public ushort Collection;
        [FieldOffset(12)] private byte _range;
        [FieldOffset(56)] private ushort _usageMin;
        [FieldOffset(58)] private ushort _usageMax;
        public readonly bool Alias => _alias != 0;
        public readonly bool Contains(ushort usage) => _range != 0
            ? usage >= _usageMin && usage <= _usageMax : usage == _usageMin;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct HidValueCaps
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] private byte _alias;
        [FieldOffset(6)] public ushort Collection;
        [FieldOffset(12)] private byte _range;
        [FieldOffset(15)] private byte _absolute;
        [FieldOffset(16)] private byte _hasNull;
        [FieldOffset(18)] public ushort BitSize;
        [FieldOffset(20)] private ushort _reportCount;
        [FieldOffset(40)] public int LogicalMin;
        [FieldOffset(44)] public int LogicalMax;
        [FieldOffset(56)] public ushort UsageMin;
        [FieldOffset(58)] private ushort _usageMax;
        public readonly bool Alias => _alias != 0;
        public readonly bool Absolute => _absolute != 0;
        public readonly bool HasNull => _hasNull != 0;
        public readonly int ArrayBytes => _range == 0 && _reportCount > 1 ? (BitSize * _reportCount + 7) / 8 : 0;
        public readonly bool Contains(ushort usage) => _range != 0
            ? usage >= UsageMin && usage <= _usageMax : usage == UsageMin;
        public readonly HidValueCaps ForUsage(ushort usage)
        {
            var cap = this;
            cap.UsageMin = usage;
            return cap;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidLinkNode
    {
        public ushort Usage, Page, Parent, Children, NextSibling, FirstChild;
        public uint Flags;
        public IntPtr Context;
    }

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", ExactSpelling = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsed, out HidCaps caps);
    [DllImport("hid.dll")]
    private static extern int HidP_GetValueCaps(uint type, [Out] HidValueCaps[] caps, ref ushort count, IntPtr preparsed);
    [DllImport("hid.dll")]
    private static extern int HidP_GetButtonCaps(uint type, [Out] HidButtonCaps[] caps, ref ushort count, IntPtr preparsed);
    [DllImport("hid.dll")]
    private static extern int HidP_GetLinkCollectionNodes([Out] HidLinkNode[] nodes, ref uint count, IntPtr preparsed);
    [DllImport("hid.dll")]
    private static extern uint HidP_MaxUsageListLength(uint type, ushort page, IntPtr preparsed);
    [DllImport("hid.dll")]
    private static extern int HidP_GetUsages(uint type, ushort page, ushort collection, [Out] ushort[] usages,
        ref uint count, IntPtr preparsed, IntPtr report, uint length);
    [DllImport("hid.dll")]
    private static extern int HidP_GetUsageValue(uint type, ushort page, ushort collection, ushort usage,
        out uint value, IntPtr preparsed, IntPtr report, uint length);
    [DllImport("hid.dll")]
    private static extern int HidP_GetUsageValueArray(uint type, ushort page, ushort collection, ushort usage,
        [Out] byte[] value, ushort valueLength, IntPtr preparsed, IntPtr report, uint length);
}
