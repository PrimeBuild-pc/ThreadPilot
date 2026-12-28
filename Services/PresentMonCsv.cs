namespace ThreadPilot.Services;

using System.Globalization;
using System.IO;
using Microsoft.VisualBasic.FileIO;

internal sealed record FrameStream(string Application, int Pid, string Chain)
{
    public override string ToString() => $"{Application} · PID {Pid} · {Chain}";
}

internal sealed record FrameSample(FrameStream Stream, double Ms, bool? Dropped);

internal sealed class FrameColumns
{
    private readonly int app, pid, chain, ms, dropped, width;

    internal FrameColumns(string[] header)
    {
        this.width = header.Length;
        this.app = Array.IndexOf(header, "Application");
        this.pid = Array.IndexOf(header, "ProcessID");
        this.chain = Array.IndexOf(header, "SwapChainAddress");
        this.ms = Array.FindIndex(header, h => string.Equals(h, "msBetweenPresents", StringComparison.OrdinalIgnoreCase));
        this.dropped = Array.IndexOf(header, "Dropped");
        if (new[] { this.app, this.pid, this.chain, this.ms }.Min() < 0 || header.Distinct(StringComparer.OrdinalIgnoreCase).Count() != header.Length)
            throw new InvalidDataException("Expected PresentMon 2.6.0 --v1_metrics (Application, ProcessID, SwapChainAddress, MsBetweenPresents).");
    }

    internal FrameSample Read(string[] row)
    {
        if (row.Length != this.width || !int.TryParse(row[this.pid], out var id) || id <= 0
            || row[this.app].Length == 0 || row[this.chain].Length == 0
            || !double.TryParse(row[this.ms], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            || !double.IsFinite(value) || value < 0 || value > TimeSpan.FromDays(1).TotalMilliseconds)
            throw new InvalidDataException("Invalid PresentMon interval or process identity.");

        bool? lost = this.dropped < 0 ? null : row[this.dropped] switch
        {
            "1" => true, "0" => false, _ => throw new InvalidDataException("Invalid Dropped field."),
        };
        return new(new(row[this.app], id, row[this.chain]), value, lost);
    }
}

internal sealed record CaptureResult(FrameStream Stream, int Count, int? Dropped, double Seconds,
    double Median, double P99, double SpikesPerMinute, double[] Peaks)
{
    // Shared by every stream read from one CSV, so streams of one capture never count as independent runs.
    internal Guid Capture { get; init; } = Guid.NewGuid();

    // Seconds from the first interval that contain a frame slower than 33.3 ms.
    internal int[] SlowSeconds { get; init; } = [];

    // Rough 0-100 guide for non-experts: 100 = slow frames as fast as typical ones; spikes and drops lower it.
    internal double Smoothness => Math.Round(100 * Math.Min(1, this.Median / this.P99)
        * (1 - Math.Min(this.SpikesPerMinute, 30) / 60)
        * (this.Dropped is int d && this.Count > 0 ? (this.Count - d) / (double)this.Count : 1));
}

internal sealed record PairsVerdict(int Count, double AMin, double AMax, double BMin, double BMax, string? Winner);

internal sealed class CapturePairs
{
    private readonly List<(CaptureResult A, CaptureResult B)> pairs = new();
    internal string? Game => this.pairs.FirstOrDefault().A?.Stream.Application;
    internal bool Supported { get; private set; }

    // Messages are resource keys; the window localizes them.
    internal PairsVerdict Add(CaptureResult a, CaptureResult b)
    {
        if (!string.Equals(a.Stream.Application, b.Stream.Application, StringComparison.OrdinalIgnoreCase)
            || (this.Game != null && !string.Equals(a.Stream.Application, this.Game, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("CaptureComparison_PairSameGame");
        // Allow the boundary interval at the end of a 30-second segment.
        if (a.Seconds < 29.9 || b.Seconds < 29.9)
            throw new InvalidOperationException("CaptureComparison_PairTooShort");
        if (SameRun(a, b) || this.pairs.Any(p => SameRun(p.A, a) || SameRun(p.B, a) || SameRun(p.A, b) || SameRun(p.B, b)))
            throw new InvalidOperationException("CaptureComparison_PairReused");
        this.pairs.Add((a, b));
        var aMin = this.pairs.Min(p => p.A.P99);
        var aMax = this.pairs.Max(p => p.A.P99);
        var bMin = this.pairs.Min(p => p.B.P99);
        var bMax = this.pairs.Max(p => p.B.P99);
        this.Supported = this.pairs.Count >= 3 && (aMax < bMin || bMax < aMin);
        return new(this.pairs.Count, aMin, aMax, bMin, bMax, this.Supported ? (aMax < bMin ? "A" : "B") : null);
    }

    private static bool SameRun(CaptureResult x, CaptureResult y) => x.Capture == y.Capture || (x.Stream == y.Stream && x.Count == y.Count
        && x.Seconds == y.Seconds && x.Peaks.SequenceEqual(y.Peaks));

    internal void Clear()
    {
        this.pairs.Clear();
        this.Supported = false;
    }
}

internal static class PresentMonCsv
{
    public static CaptureResult[] Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(path);
        if (file.Length > 512L * 1024 * 1024) throw new InvalidDataException("Maximum CSV size is 512 MiB.");
        // Same file content gives the same id, so re-importing one CSV as A and B never counts as two runs.
        var capture = new Guid(System.Security.Cryptography.SHA256.HashData(file).AsSpan(0, 16));
        file.Position = 0;
        using var parser = new TextFieldParser(file);
        parser.SetDelimiters(",");
        var schema = new FrameColumns(parser.ReadFields() ?? []);
        var groups = new Dictionary<FrameStream, (List<double> Values, int? Lost)>();
        var count = 0;
        while (!parser.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            var frame = schema.Read(parser.ReadFields() ?? []);
            if (frame.Ms == 0) continue;
            if (++count > 4_000_000) throw new InvalidDataException("Maximum capture length is 4 million intervals.");
            if (!groups.TryGetValue(frame.Stream, out var group))
            {
                if (groups.Count >= 256) throw new InvalidDataException("Maximum number of streams is 256.");
                group = (new(), frame.Dropped.HasValue ? 0 : null);
            }

            group.Values.Add(frame.Ms);
            if (frame.Dropped == true) group.Lost++;
            groups[frame.Stream] = group;
        }

        if (groups.Count == 0) throw new InvalidDataException("No valid frame intervals.");
        return groups.Select(pair =>
        {
            token.ThrowIfCancellationRequested();
            var values = pair.Value.Values;
            var peaks = values.Chunk((values.Count + 239) / 240).Select(chunk => chunk.Max()).ToArray();
            var seconds = values.Sum() / 1000;
            var spikes = values.Count(ms => ms > 33.3);
            var slowSeconds = SlowSecondsOf(values);
            values.Sort();
            return new CaptureResult(pair.Key, values.Count, pair.Value.Lost, seconds,
                (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2,
                values[(int)Math.Ceiling(values.Count * 0.99) - 1], spikes * 60 / seconds, peaks) { Capture = capture, SlowSeconds = slowSeconds };
        }).ToArray();
    }

    private static int[] SlowSecondsOf(List<double> values)
    {
        var slow = new SortedSet<int>();
        double time = 0;
        foreach (var ms in values)
        {
            if (ms > 33.3) slow.Add((int)((time + (ms / 2)) / 1000));
            time += ms;
        }

        return [.. slow];
    }
}
