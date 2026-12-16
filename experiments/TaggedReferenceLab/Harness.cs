using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace TaggedReferenceLab;

internal static class Harness
{
    private static readonly TimeSpan CaseTimeout = TimeSpan.FromSeconds(120);

    public static int Run(IReadOnlyDictionary<string, CaseSpec> cases)
    {
        string projectDirectory = FindProjectDirectory();
        string configuredDirectory = Environment.GetEnvironmentVariable("LAB_RESULTS_DIR") ?? "results";
        string resultsDirectory = Path.IsPathRooted(configuredDirectory)
            ? configuredDirectory
            : Path.Combine(projectDirectory, configuredDirectory);
        Directory.CreateDirectory(resultsDirectory);

        var results = new List<HarnessCaseResult>();
        Console.WriteLine($"# harness: {cases.Count} cases, project={projectDirectory}");
        Console.WriteLine($"# runtime: {RuntimeInformation.FrameworkDescription}, aot={!RuntimeFeature.IsDynamicCodeSupported}");
        Console.WriteLine($"# results: {resultsDirectory}");
        Console.WriteLine();

        foreach (var (name, spec) in cases)
        {
            var result = RunOne(name, spec, resultsDirectory);
            results.Add(result);

            string match = Matches(spec.ExpectationForCurrentRuntime, result.Status) ? "match" : "MISMATCH";
            Console.WriteLine($"{name,-32} exit={result.ExitCodeHex,-12} status={result.Status,-10} expected={spec.ExpectationForCurrentRuntime,-7} {match}");
            if (!string.IsNullOrWhiteSpace(result.KeyOutput))
            {
                Console.WriteLine($"    {result.KeyOutput.Replace("\n", " | ")}");
            }
        }

        string jsonPath = Path.Combine(resultsDirectory, "latest.json");
        File.WriteAllText(jsonPath, BuildJson(results));

        string markdownPath = Path.Combine(resultsDirectory, "summary.md");
        File.WriteAllText(markdownPath, BuildMarkdown(results));

        Console.WriteLine();
        Console.WriteLine($"json: {jsonPath}");
        Console.WriteLine($"markdown: {markdownPath}");

        int mismatches = results.Count(r => !Matches(r.Expectation, r.Status));
        return mismatches == 0 ? 0 : 1;
    }

    private static HarnessCaseResult RunOne(string name, CaseSpec spec, string resultsDirectory)
    {
        string processPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Environment.ProcessPath is null");
        string assemblyPath = typeof(Harness).Assembly.Location;
        bool isDotnetHost = Path.GetFileNameWithoutExtension(processPath)
            .Equals("dotnet", StringComparison.OrdinalIgnoreCase);

        // The lab runs under a Windows file sandbox that denies named pipes. A C#
        // Process with RedirectStandardOutput uses anonymous pipes, so instead let
        // cmd.exe redirect the child's stdout/stderr to files. Child processes with
        // inherited stdio are allowed; the harness only reads the files afterwards.
        string rawDirectory = Path.Combine(resultsDirectory, "raw");
        Directory.CreateDirectory(rawDirectory);
        string safeName = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        string stdoutPath = Path.Combine(rawDirectory, safeName + ".out.txt");
        string stderrPath = Path.Combine(rawDirectory, safeName + ".err.txt");

        string invocation = isDotnetHost
            ? $"\"{processPath}\" exec \"{assemblyPath}\" \"{name}\""
            : $"\"{processPath}\" \"{name}\"";

        string arguments = $"/d /s /c \"{invocation} > \"{stdoutPath}\" 2> \"{stderrPath}\"\"";

        var startInfo = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
        };

        foreach (var (key, value) in spec.Environment)
        {
            startInfo.Environment[key] = value;
        }

        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

        var result = new HarnessCaseResult
        {
            Name = name,
            Description = spec.Description,
            Expectation = spec.ExpectationForCurrentRuntime,
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        if (!process.WaitForExit((int)CaseTimeout.TotalMilliseconds))
        {
            result.TimedOut = true;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // already gone
            }

            process.WaitForExit();
        }

        result.ExitCode = process.ExitCode;
        result.StdOut = ReadIfPresent(stdoutPath);
        result.StdErr = ReadIfPresent(stderrPath);
        result.Status = Classify(result);
        result.KeyOutput = PickKeyOutput(result);
        return result;
    }

    private static string ReadIfPresent(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch (IOException)
        {
            return "";
        }
    }

    private static string Classify(HarnessCaseResult result)
    {
        if (result.TimedOut) return "timeout";

        string? statusLine = result.StdOut
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("STATUS ", StringComparison.Ordinal));

        if (statusLine is null)
        {
            return "terminated";
        }

        if (statusLine.Contains("survived", StringComparison.Ordinal))
        {
            return "survived";
        }

        if (statusLine.Contains("exception", StringComparison.Ordinal))
        {
            return "exception";
        }

        return "other";
    }

    private static bool Matches(string expectation, string observed) => expectation switch
    {
        "survive" => observed == "survived",
        "crash" => observed is "terminated" or "exception",
        _ => observed is "survived" or "terminated" or "exception",
    };

    private static string PickKeyOutput(HarnessCaseResult result)
    {
        var wantedPrefixes = new[]
        {
            "static_address=", "tagged_static=", "heap_probe_min=", "heap_probe_max=",
            "real_object_generation=", "probe=", "probe_via_untagged=", "generation_",
            "before=", "after", "same=", "element_", "target=", "alive=",
            "holder_alive=", "child_alive", "finalized_count=", "moved=",
            "weak_alive=", "tagged_after", "hash=", "is_string=", "equals=",
            "type=", "text=", "suppressed=", "added=", "runtime=", "GC server=",
            "value_", "tagged_after",
        };

        var lines = result.StdOut
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Where(line => wantedPrefixes.Any(prefix => line.StartsWith(prefix, StringComparison.Ordinal)))
            .Take(6)
            .ToList();

        if (!string.IsNullOrWhiteSpace(result.StdErr) && (result.Status == "terminated" || lines.Count == 0))
        {
            var errorLines = result.StdErr
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .Take(2);
            lines.AddRange(errorLines.Select(line => "stderr: " + line));
        }

        string joined = string.Join("\n", lines);
        return joined.Length <= 500 ? joined : joined[..500] + "...";
    }

    private static string BuildJson(IReadOnlyList<HarnessCaseResult> results)
    {
        var builder = new StringBuilder();
        builder.AppendLine("[");
        for (int i = 0; i < results.Count; i++)
        {
            var result = results[i];
            builder.Append("  {");
            builder.Append($"\"name\":\"{EscapeJson(result.Name)}\",");
            builder.Append($"\"description\":\"{EscapeJson(result.Description)}\",");
            builder.Append($"\"expectation\":\"{EscapeJson(result.Expectation)}\",");
            builder.Append($"\"exitCode\":{result.ExitCode},");
            builder.Append($"\"exitCodeHex\":\"{result.ExitCodeHex}\",");
            builder.Append($"\"timedOut\":{(result.TimedOut ? "true" : "false")},");
            builder.Append($"\"status\":\"{EscapeJson(result.Status)}\",");
            builder.Append($"\"keyOutput\":\"{EscapeJson(result.KeyOutput)}\",");
            builder.Append($"\"stdout\":\"{EscapeJson(result.StdOut)}\",");
            builder.Append($"\"stderr\":\"{EscapeJson(result.StdErr)}\"");
            builder.Append('}');
            if (i + 1 < results.Count) builder.Append(',');
            builder.AppendLine();
        }

        builder.AppendLine("]");
        return builder.ToString();
    }

    private static string EscapeJson(string value)
    {
        var builder = new StringBuilder(value.Length + 16);
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        builder.Append($"\\u{(int)c:X4}");
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    private static string BuildMarkdown(IReadOnlyList<HarnessCaseResult> results)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Tagged-reference lab: raw run summary");
        builder.AppendLine();
        builder.AppendLine($"- generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        builder.AppendLine($"- runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        builder.AppendLine($"- process: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        builder.AppendLine();
        builder.AppendLine("| case | expected | exit | observed | key output |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");

        foreach (var result in results)
        {
            string key = result.KeyOutput
                .Replace("|", "\\|")
                .Replace("\n", "<br>");
            builder.AppendLine($"| `{result.Name}` | {result.Expectation} | `{result.ExitCodeHex}` | {result.Status} | {key} |");
        }

        builder.AppendLine();
        builder.AppendLine("`terminated` means the child process ended without printing a `STATUS` line, normally because an access violation or another fatal runtime error killed it.");
        return builder.ToString();
    }

    private static string FindProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TaggedReferenceLab.csproj")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Environment.CurrentDirectory;
    }
}
