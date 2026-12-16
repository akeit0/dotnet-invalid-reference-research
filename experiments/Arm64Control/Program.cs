using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class Program
{
    private static byte probe = 0x5A;
    private static readonly nuint Tag = unchecked((nuint)(1UL << 63));
    private readonly record struct Slot(nuint Bits, byte[] Child);

    private static unsafe nuint ProbeAddress()
    {
        fixed (byte* p = &probe) return (nuint)p;
    }

    // Pin only while sampling. Never dereference a saved address.
    private static unsafe nuint Sample(byte[] data)
    {
        fixed (byte* p = data) return (nuint)p;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<byte[]> Weak, nuint Before, int Generation) Populate(Slot[] destination, nuint tagged)
    {
        byte[] child = [0xA5];
        Slot[] source = [new(tagged, child)];
        Array.Copy(source, destination, 1);
        return (new(child), Sample(child), GC.GetGeneration(child));
    }

    private static void Collect() =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

    private static int Main()
    {
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture} mono={Type.GetType("Mono.Runtime") != null}");
        if (IntPtr.Size != 8) return 2;
        nuint page = (nuint)Environment.SystemPageSize;
        nuint address = ProbeAddress();
        nuint tagged = address | Tag;
        Console.WriteLine($"page={page} maxGen={GC.MaxGeneration} slotSize={Unsafe.SizeOf<Slot>()} containsRefs={RuntimeHelpers.IsReferenceOrContainsReferences<Slot>()}");
        Console.WriteLine($"static=0x{address:X16} tagged=0x{tagged:X16}");
        foreach (nuint n in new nuint[] { 0xFFF, 0x1000, 0x3FFF, 0x4000, tagged })
            Console.WriteLine($"0x{n:X16} belowPageUnsigned={n < page} belowPageSigned={(nint)n < (nint)page}");

        var slots = new Slot[1];
        Collect();
        Collect();
        int parent = GC.GetGeneration(slots);
        var (weak, before, young) = Populate(slots, tagged);
        GC.Collect(0, GCCollectionMode.Forced, blocking: true);
        bool alive0 = weak.TryGetTarget(out _);
        Collect();
        var slot = slots[0];
        bool sameChild = weak.TryGetTarget(out var target) && ReferenceEquals(target, slot.Child);
        bool sameBits = slot.Bits == tagged && (slot.Bits & ~Tag) == ProbeAddress();
        Console.WriteLine($"parentGen={parent} childGen={young}->{GC.GetGeneration(slot.Child)} aliveAfterGen0={alive0} sameChild={sameChild} childDataMoved={before != Sample(slot.Child)} sameBits={sameBits}");

        // A normal checked array store, with a valid but incompatible object.
        object[] strings = new string[1];
        bool rejected = false;
        try { strings[0] = slot.Child; }
        catch (ArrayTypeMismatchException) { rejected = true; }
        Console.WriteLine($"arrayTypeMismatch={rejected}");
        bool passed = alive0 && sameChild && slot.Child[0] == 0xA5 && sameBits && rejected;
        Console.WriteLine(passed ? "PASS" : "FAIL");
        return passed ? 0 : 1;
    }
}
