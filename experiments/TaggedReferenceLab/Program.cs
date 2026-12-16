using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace TaggedReferenceLab;

internal static class Program
{
    internal static object? StaticRoot;

    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // Redirected stdout may not have a console code page to change.
        }

        var cases = CaseCatalog.Create();

        if (args.Length == 0 || args[0] is "harness" or "all")
        {
            return Harness.Run(cases);
        }

        if (args[0] is "--list" or "list")
        {
            foreach (var (name, spec) in cases)
            {
                Console.WriteLine($"{name,-32} expected={spec.Expectation,-7} {spec.Description}");
            }

            return 0;
        }

        if (!cases.TryGetValue(args[0], out var selected))
        {
            Console.Error.WriteLine($"unknown case: {args[0]}");
            Console.Error.WriteLine("use --list");
            return 64;
        }

        return RunCase(selected);
    }

    private static int RunCase(CaseSpec spec)
    {
        Console.WriteLine($"CASE {spec.Name}");
        Console.WriteLine($"RUNTIME {RuntimeInformation.FrameworkDescription} | version={Environment.Version} | arch={RuntimeInformation.ProcessArchitecture} | os={RuntimeInformation.OSDescription}");
        Console.WriteLine($"GC server={GCSettings.IsServerGC} latency={GCSettings.LatencyMode}");

        try
        {
            spec.Body();
            Console.WriteLine("STATUS survived");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"STATUS exception {ex.GetType().FullName}: {ex.Message}");
            Console.Error.WriteLine(ex);
            return 2;
        }
        finally
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
    }

    /// <summary>Full, compacting, blocking collection with a finalizer drain.</summary>
    internal static void FullCollect()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    internal static void CollectGen0()
    {
        GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    internal static void Write(string key, string value) => Console.WriteLine($"{key}={value}");

    internal static void Write(string key, nuint value) => Console.WriteLine($"{key}={Bits.Hex(value)}");
}

internal static class StaticData
{
    // A static field whose storage lives for the whole process. The address is not a
    // GC-heap address, which is the property the tagged-reference idea needs.
    public static byte Probe = 0x5A;
    public static int ProbeInt = 0x1234_5678;

    public static nuint ProbeAddress
    {
        get
        {
            unsafe
            {
                return (nuint)Unsafe.AsPointer(ref Probe);
            }
        }
    }

    public static nuint ProbeIntAddress
    {
        get
        {
            unsafe
            {
                return (nuint)Unsafe.AsPointer(ref ProbeInt);
            }
        }
    }
}

internal sealed class Holder
{
    public object? Value;
}

internal struct ValueHolder
{
    public object? Value;
}

internal sealed class HolderOfStruct
{
    public ValueHolder Inner;
}

internal sealed class FinalizableHolder
{
    public static int Finalized;

    public object? Value;

    ~FinalizableHolder()
    {
        Interlocked.Increment(ref Finalized);
    }
}

internal sealed class HarnessCaseResult
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Expectation { get; set; } = "";
    public int ExitCode { get; set; }
    public string ExitCodeHex => $"0x{(uint)ExitCode:X8}";
    public bool TimedOut { get; set; }
    public string StdOut { get; set; } = "";
    public string StdErr { get; set; } = "";
    public string Status { get; set; } = "";
    public string KeyOutput { get; set; } = "";
}

internal sealed class CaseSpec
{
    public required string Name { get; init; }
    public required string Description { get; init; }

    /// <summary>"survive", "crash", or "unknown".</summary>
    public required string Expectation { get; init; }

    /// <summary>Expectation when the harness itself runs under NativeAOT.</summary>
    public string? ExpectationAot { get; set; }

    public string ExpectationForCurrentRuntime =>
        RuntimeFeature.IsDynamicCodeSupported ? Expectation : (ExpectationAot ?? Expectation);

    public required Action Body { get; init; }
    public Dictionary<string, string> Environment { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public static CaseSpec Create(string name, string description, string expectation, Action body,
        params (string Key, string Value)[] environment)
    {
        var spec = new CaseSpec
        {
            Name = name,
            Description = description,
            Expectation = expectation,
            Body = body,
        };

        foreach (var (key, value) in environment)
        {
            spec.Environment[key] = value;
        }

        return spec;
    }
}
