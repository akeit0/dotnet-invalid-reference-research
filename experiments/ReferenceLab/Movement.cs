using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static partial class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<byte[]> MakeGaps(byte[]?[] slots, nuint[] before)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            var bytes = new byte[1000];
            bytes[0] = (byte)(i + 1);
            bytes[^1] = (byte)(255 - i);
            slots[i] = bytes;
            before[i] = Snapshot(bytes);
        }
        var weak = new WeakReference<byte[]>(slots[5]!);
        slots[0] = slots[5] = slots[6] = slots[13] = null;
        return weak;
    }

    private static int Movement(bool pin, bool gap)
    {
        const int count = 18;
        var slots = new byte[]?[count];
        var before = new nuint[count];
        var after = new nuint[count];
        GCHandle handle = default;
        Collect(GC.MaxGeneration);
        int start = GC.CollectionCount(0);
        var weak = MakeGaps(slots, before);
        if (gap) slots[10] = null;
        try
        {
            if (pin) handle = GCHandle.Alloc(slots[9], GCHandleType.Pinned);
            Collect(0);
            for (int i = 0; i < count; i++)
            {
                if (slots[i] is not byte[] bytes) continue;
                after[i] = Snapshot(bytes);
                if (bytes[0] != i + 1 || bytes[^1] != 255 - i)
                    throw new InvalidOperationException("Array contents changed");
            }
            var info = GC.GetGCMemoryInfo();
            int collections = GC.CollectionCount(0) - start;
            bool alive = weak.TryGetTarget(out _);
            Console.WriteLine($"gc={info.Index} generation={info.Generation} compacted={info.Compacted} collections={collections} pin={pin} gap={gap} weak5={alive}");
            for (int i = 0; i < count; i++)
                Console.WriteLine($"slot={i} old={before[i]:X} new={after[i]:X}");
            GC.KeepAlive(slots);
            return collections == 1 && info.Compacted && !alive && (!pin || before[9] == after[9]) ? 0 : 1;
        }
        finally
        {
            if (handle.IsAllocated) handle.Free();
        }
    }
}
