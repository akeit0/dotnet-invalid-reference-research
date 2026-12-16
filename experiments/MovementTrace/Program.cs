using Microsoft.Diagnostics.Tracing;
using System.Text.RegularExpressions;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: MovementTrace <file.nettrace> <ReferenceLab stdout>");
    return 2;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

string log = File.ReadAllText(args[1]);
var header = Regex.Match(log, @"gc=(\d+) generation=0 compacted=True collections=1 pin=(True|False) gap=(True|False) weak5=False");
if (!header.Success) return Fail("Expected one compacting Gen0 collection and a cleared weak reference.");
int gc = int.Parse(header.Groups[1].Value);
bool pin = bool.Parse(header.Groups[2].Value), gap = bool.Parse(header.Groups[3].Value);
var slots = Regex.Matches(log, @"slot=(\d+) old=([0-9A-F]+) new=([0-9A-F]+)")
    .ToDictionary(m => int.Parse(m.Groups[1].Value),
                  m => (Old: Convert.ToUInt64(m.Groups[2].Value, 16), New: Convert.ToUInt64(m.Groups[3].Value, 16)));
if (slots.Count != 18) return Fail("Incomplete slot log.");

using var source = new EventPipeEventSource(args[0]);
var ranges = new List<(ulong Old, ulong New, ulong Length)>();
bool active = false;
int starts = 0, stops = 0;
source.Clr.GCStart += e =>
{
    active = e.Count == gc && e.Depth == 0;
    if (active) starts++;
};
source.Clr.GCStop += e =>
{
    if (active && e.Count == gc) { stops++; active = false; }
};
source.Clr.GCBulkMovedObjectRanges += e =>
{
    if (!active) return;
    for (int i = 0; i < e.Count; i++)
    {
        var v = e.Values(i);
        ranges.Add((v.OldRangeBase, v.NewRangeBase, checked((ulong)v.RangeLength)));
    }
};
source.Process();
if (starts != 1 || stops != 1 || source.EventsLost != 0)
    return Fail("Missing or ambiguous GC events.");
Console.WriteLine($"{header.Value} ranges={ranges.Count}");
for (int i = 0; i < ranges.Count; i++)
{
    var r = ranges[i];
    Console.WriteLine($"range={i} old={r.Old:X} new={r.New:X} length={r.Length}");
}

int matched = 0;
for (int i = 0; i < slots.Count; i++)
{
    var (old, current) = slots[i];
    var hits = ranges.FindAll(r => old >= r.Old && old - r.Old < r.Length);
    if (i is 0 or 5 or 6 or 13 || (gap && i == 10))
    {
        if (current != 0 || hits.Count != 0) return Fail($"Unexpected survivor at {i}");
        continue;
    }
    if (hits.Count != 1) return Fail($"Expected one range for slot {i}, found {hits.Count}");
    var range = hits[0];
    ulong offset = old - range.Old;
    ulong expected = checked(range.New + offset);
    long delta = (long)current - (long)old;
    Console.WriteLine($"slot={i} range={ranges.IndexOf(range)} offset={offset} predicted={expected:X} observed={current:X} delta={delta}");
    if (current != expected || (pin && i == 9 && delta != 0))
        return Fail($"Address mismatch at {i}");
    matched++;
}
Console.WriteLine($"PASS matched={matched}");
return 0;
