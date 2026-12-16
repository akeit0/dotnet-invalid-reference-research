using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static partial class Program
{
    private struct Entry
    {
        public object? Child;
        public nuint Bits;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Collect(int generation) =>
        GC.Collect(generation, GCCollectionMode.Forced, blocking: true, compacting: true);

    // Diagnostic snapshot only. Never convert the integer back to a reference.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static nuint Snapshot(object? value) => Unsafe.As<object?, nuint>(ref value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<object> Populate(Entry[] parent, bool keep)
    {
        object child = new byte[128];
        parent[0] = new Entry { Child = keep ? child : null, Bits = Snapshot(child) };
        return new(child);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Observe(Entry[] parent, WeakReference<object> weak, string stage, bool keep)
    {
        Entry entry = parent[0];
        bool alive = weak.TryGetTarget(out var target);
        nuint current = Snapshot(entry.Child);
        Console.WriteLine($"{stage} bits=0x{entry.Bits:X} child=0x{current:X} alive={alive} gen={(alive ? GC.GetGeneration(target!) : -1)}");
        return alive == keep && ReferenceEquals(entry.Child, target);
    }

    private static bool Run(string kind, Entry[] parent, bool keep)
    {
        Collect(GC.MaxGeneration);
        Collect(GC.MaxGeneration);
        Console.WriteLine($"{kind} parentGen={GC.GetGeneration(parent)}");
        nuint start = Snapshot(parent);
        var weak = Populate(parent, keep);
        nuint bits = parent[0].Bits;
        bool ok = bits != 0 && (!keep || bits == Snapshot(parent[0].Child));
        if (keep) ok &= Observe(parent, weak, "start", true);
        Collect(0);
        ok &= Observe(parent, weak, "gen0 ", keep) && parent[0].Bits == bits;
        Collect(GC.MaxGeneration);
        ok &= Observe(parent, weak, "full ", keep) && parent[0].Bits == bits;
        Console.WriteLine($"parentMoved={start != Snapshot(parent)}");
        GC.KeepAlive(parent);
        return ok;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LocalLastUse()
    {
        var child = new byte[128];
        var weak = new WeakReference<byte[]>(child);
        Collect(GC.MaxGeneration);
        bool alive = weak.TryGetTarget(out _);
        return alive;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LocalKeepAlive()
    {
        var child = new byte[128];
        var weak = new WeakReference<byte[]>(child);
        Collect(GC.MaxGeneration);
        bool alive = weak.TryGetTarget(out _);
        GC.KeepAlive(child);
        return alive;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Interior(ref byte item)
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        static unsafe nuint Sample(ref byte b)
        {
            fixed (byte* p = &b) return (nuint)p;
        }
        nuint before = Sample(ref item);
        Collect(GC.MaxGeneration);
        nuint after = Sample(ref item);
        item = 123;
        Console.WriteLine($"interior before=0x{before:X} after=0x{after:X} moved={before != after}");
        return before != 0 && after != 0;
    }

    private static int Main(string[] args)
    {
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.RuntimeIdentifier} server={GCSettings.IsServerGC} maxGen={GC.MaxGeneration}");
        if (args is ["--desc"]) return Layout.Inspect();
        if (args is ["--cards"]) return Cards.Run();
        if (args is ["--move"] or ["--pin"] or ["--pin-gap"])
            return Movement(pin: args[0] != "--move", gap: args[0] == "--pin-gap");
        bool ok = Run("small", new Entry[1], true);
        ok &= Run("large", new Entry[10000], true);
        ok &= Run("pinned", GC.AllocateArray<Entry>(1, pinned: true), true);
        ok &= Run("bits-only", new Entry[1], false);
        var data = new byte[100];
        ok &= Interior(ref data[50]) && data[50] == 123;
        bool without = LocalLastUse(), with = LocalKeepAlive();
        Console.WriteLine($"local withoutKeepAlive={without} withKeepAlive={with}");
        ok &= with;
        Console.WriteLine(ok ? "PASS" : "FAIL");
        if (args is ["--pause"])
        {
            Console.WriteLine($"Ready pid={Environment.ProcessId}");
            Console.ReadLine();
        }
        return ok ? 0 : 1;
    }

    private static class Layout
    {
        // Private CoreCLR layout, restricted to the build used in the article.
        internal static unsafe int Inspect()
        {
            if (!RuntimeFeature.IsDynamicCodeSupported || RuntimeInformation.RuntimeIdentifier != "osx-arm64"
                || Environment.Version != new Version(10, 0, 3)
                || !File.Exists(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "libcoreclr.dylib")))
                throw new PlatformNotSupportedException("Requires macOS ARM64 CoreCLR 10.0.3.");

            foreach (Type type in new[] { typeof(nuint[]), typeof(object[]), typeof(Entry), typeof(Entry[]) })
            {
                long* mt = (long*)type.TypeHandle.Value;
                bool refs = (mt[0] & 0x01000000) != 0;
                long size = mt[0] >>> 32;
                Console.Write($"{type.Name} base={size} refs={refs}");
                if (!refs)
                {
                    Console.WriteLine();
                    if (type != typeof(nuint[])) return 1;
                    continue;
                }
                long count = mt[-1];
                if (count != (type == typeof(Entry[]) ? -1 : 1)) return 1;
                Console.Write($" series={count} offset={mt[-2]}");
                if (count > 0) Console.WriteLine($" adjusted={mt[-3]}");
                else Console.WriteLine($" pointers={(uint)mt[-3]} skip={mt[-3] >>> 32} stride={Unsafe.SizeOf<Entry>()}");
            }
            return 0;
        }
    }
}
