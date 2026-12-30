namespace ThreadPilot.Services;

using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

// What was true on this PC while a guided capture was recorded. Saved next to the CSV, which stays untouched.
// A null field means "could not be read"; an empty string or list means "nothing there".
internal sealed record CaptureContext
{
    internal const int CurrentVersion = 1;

    public int Version { get; init; }

    // Same id as CaptureResult.Capture, so a sidecar left beside another CSV is not shown for it.
    public Guid? Capture { get; init; }

    public string? AppVersion { get; init; }

    public string? Process { get; init; }

    public DateTimeOffset? Start { get; init; }

    public DateTimeOffset? End { get; init; }

    public string? Priority { get; init; }

    public string? Affinity { get; init; }

    public string? CpuSets { get; init; }

    public string[]? Rules { get; init; }

    public bool? GameBoostEnabled { get; init; }

    public string? GameBoostMode { get; init; }

    public string? GameBoostSession { get; init; }

    public bool? GameBoostCpuSets { get; init; }

    public string? PowerPlan { get; init; }

    public string[]? Changes { get; init; }

    // Busiest processes other than the game, second by second.
    public LoadSample[]? Load { get; init; }

    // Processes that made the game wait for the CPU, longest first.
    public ProcessWait[]? Waits { get; init; }

    // What the slow frames coincide with.
    public StutterReport? Stutter { get; init; }

    internal static string PathFor(string csvPath) => csvPath + ".context.json";

    internal static Guid CaptureId(Stream csv) => new(System.Security.Cryptography.SHA256.HashData(csv).AsSpan(0, 16));

    // False leaves the CSV as it is: the context is extra information.
    internal static async Task<bool> TryWriteAsync(string csvPath, CaptureContext context)
    {
        try
        {
            using var json = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
                context with { Version = CurrentVersion }, new JsonSerializerOptions { WriteIndented = true }));
            await AtomicFileWriter.SaveExportAsync(PathFor(csvPath), json);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    // Problem is a resource key that says why there is no context. Never throws: metrics stay comparable.
    internal static (CaptureContext? Context, string? Problem) Read(string csvPath, Guid capture)
    {
        try
        {
            var file = new FileInfo(PathFor(csvPath));
            if (!file.Exists) return (null, "CaptureComparison_ContextMissing");
            if (file.Length > 1024 * 1024) return (null, "CaptureComparison_ContextInvalid");
            using var json = JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            if (!json.RootElement.TryGetProperty(nameof(Version), out var version) || !version.TryGetInt32(out var number))
                return (null, "CaptureComparison_ContextInvalid");
            if (number != CurrentVersion) return (null, "CaptureComparison_ContextUnsupported");
            var context = json.RootElement.Deserialize<CaptureContext>()!;
            return context.Capture == capture ? (context, null) : (null, "CaptureComparison_ContextMismatch");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (null, "CaptureComparison_ContextInvalid");
        }
    }

    // Removes folders, and so user names, from free text. A path with a file keeps only the file name.
    internal static string WithoutPaths(string text)
    {
        text = Regex.Replace(text, @"(?<![A-Za-z])[A-Za-z]:[\\/]+Users[\\/]+[^\\/:*?""<>|\r\n,;]+", "~", RegexOptions.IgnoreCase);
        return Regex.Replace(text, @"(?:(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\|~[\\/])(?:[^\r\n""<>|:]*[\\/])?", string.Empty);
    }

    // 0,1,2,3,6 -> "0-3, 6".
    internal static string Ranges(IEnumerable<int> indexes)
    {
        var sorted = indexes.Distinct().Order().ToList();
        var parts = new List<string>();
        for (int i = 0, end; i < sorted.Count; i = end + 1)
        {
            for (end = i; end + 1 < sorted.Count && sorted[end + 1] == sorted[end] + 1; end++) { }
            parts.Add(end == i ? $"{sorted[i]}" : $"{sorted[i]}-{sorted[end]}");
        }

        return string.Join(", ", parts);
    }

    internal static string Ranges(long mask) => Ranges(Enumerable.Range(0, 64).Where(i => (mask >> i & 1) != 0));
}
