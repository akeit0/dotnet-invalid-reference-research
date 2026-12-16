using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static partial class Program
{
    // Diagnostic probe for the locally installed CoreCLR. Only reads GC metadata.
    private static unsafe class Cards
    {
        private const int Stride = 128; // 128 * sizeof(Entry) = 2048 bytes

        private static nint FindCardTableVariable()
        {
            string library = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "libcoreclr.dylib");
            if (!RuntimeFeature.IsDynamicCodeSupported || RuntimeInformation.RuntimeIdentifier != "osx-arm64"
                || Environment.Version != new Version(10, 0, 3) || !File.Exists(library))
                throw new PlatformNotSupportedException("Requires macOS ARM64 CoreCLR 10.0.3.");

            // Resolve the private symbol relative to an exported symbol in the same image.
            using var nm = Process.Start(new ProcessStartInfo("/usr/bin/nm")
            {
                ArgumentList = { library }, RedirectStandardOutput = true, UseShellExecute = false
            })!;
            var symbols = new Dictionary<string, long>();
            while (nm.StandardOutput.ReadLine() is string line)
            {
                if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var hex, _, var name]
                    && name is "_coreclr_initialize" or "_g_card_table")
                    symbols.Add(name, Convert.ToInt64(hex, 16));
            }
            nm.WaitForExit();
            if (nm.ExitCode != 0 || symbols.Count != 2)
                throw new InvalidOperationException("Required CoreCLR symbols unavailable.");
            nint anchor = NativeLibrary.GetExport(NativeLibrary.Load(library), "coreclr_initialize");
            return anchor + checked((nint)(symbols["_g_card_table"] - symbols["_coreclr_initialize"]));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Store(Entry[] parent, int index, object? child) => parent[index].Child = child;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Number(Entry[] parent, int index, nuint bits) => parent[index].Bits = bits;

        private static byte Read(byte* table, nuint slot) => Volatile.Read(ref table[slot >> 11]);

        internal static int Run()
        {
            nint variable = FindCardTableVariable();
            var parent = GC.AllocateArray<Entry>(Stride * 9, pinned: true);
            object old = new byte[128];
            Collect(2);
            Collect(2);
            if (!GC.TryStartNoGCRegion(4 * 1024 * 1024))
                throw new InvalidOperationException("Could not start a no-GC region.");
            try
            {
                return Measure(variable, parent, old);
            }
            finally
            {
                GC.EndNoGCRegion();
            }
        }

        private static int Measure(nint variable, Entry[] parent, object old)
        {
            object young = new byte[128];
            Entry[] source = [new Entry { Child = young }];
            Entry[] empty = new Entry[1];
            string[] cases = ["number", "null", "old", "young", "copy", "copyNull", "untouched"];
            Span<byte> before = stackalloc byte[cases.Length];
            Span<byte> after = stackalloc byte[cases.Length];
            int parentGen = GC.GetGeneration(parent), oldGen = GC.GetGeneration(old), youngGen = GC.GetGeneration(young);

            // Work inside the pinned array. Keep both neighboring card bytes away from other objects.
            nuint first = (nuint)Unsafe.AsPointer(ref parent[Stride].Child);
            nuint next = (nuint)Unsafe.AsPointer(ref parent[2 * Stride].Child);
            if (next - first != 2048 || parentGen != 2 || oldGen != 2 || youngGen != 0)
                throw new InvalidOperationException("Unexpected layout or generations.");

            int start = GC.CollectionCount(0);
            byte* table = *(byte**)variable;
            if (table == null) throw new InvalidOperationException("Missing card table.");
            for (int i = 0; i < cases.Length; i++) before[i] = Read(table, first + (nuint)i * 2048);

            Number(parent, Stride, Snapshot(young));
            Store(parent, Stride * 2, null);
            Store(parent, Stride * 3, old);
            Store(parent, Stride * 4, young);
            Array.Copy(source, 0, parent, Stride * 5, 1);

            Array.Copy(empty, 0, parent, Stride * 6, 1);
            for (int i = 0; i < cases.Length; i++) after[i] = Read(table, first + (nuint)i * 2048);
            Store(parent, Stride * 4, null);
            byte cleared = Read(table, first + 3 * 2048);
            int collections = GC.CollectionCount(0) - start;
            Console.WriteLine($"parentGen={parentGen} oldGen={oldGen} youngGen={youngGen} collections={collections}");
            Console.WriteLine($"table=0x{(nuint)table:X} firstSlot=0x{first:X} stride={next - first}");
            for (int i = 0; i < cases.Length; i++)
                Console.WriteLine($"{cases[i]} index={Stride * (i + 1)} before={before[i]:X2} after={after[i]:X2}");
            Console.WriteLine($"youngThenNull={cleared:X2}");
            GC.KeepAlive(parent);
            GC.KeepAlive(young);
            GC.KeepAlive(old);
            return collections == 0 && before.IndexOfAnyExcept((byte)0) < 0
                && after[0] == 0 && after[3] == 255 && after[4] == 255 && after[6] == 0 && cleared == 255 ? 0 : 1;
        }
    }
}
