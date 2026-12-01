namespace ThreadPilot.Views;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ThreadPilot.Services;

public partial class CaptureComparisonWindow : Window
{
    private CancellationTokenSource? importing;

    private CancellationTokenSource? recording;
    private TaskCompletionSource? start;
    private bool closeAfterCapture;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (this.recording != null)
        {
            e.Cancel = true;
            this.closeAfterCapture = true;
            this.recording.Cancel();
        }
        base.OnClosing(e);
    }

    private void StartSegment(object sender, RoutedEventArgs e)
    {
        this.start?.TrySetResult();
        this.StartMeasurement.IsEnabled = false;
    }

    private void CancelCapture(object sender, RoutedEventArgs e) => this.recording?.Cancel();

    private async void ArmGame(object sender, RoutedEventArgs e)
    {
        var game = new OpenFileDialog { Filter = "Game executable|*.exe" };
        if (game.ShowDialog(this) != true) return;
        using var source = new CancellationTokenSource();
        this.recording = source;
        this.start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        this.Arm.IsEnabled = false;
        this.StopCapture.IsEnabled = true;
        string? temp = null;
        try
        {
            temp = System.IO.Path.GetTempFileName();
            var progress = new Progress<string>(message =>
            {
                this.RecorderStatus.Text = message;
                this.StartMeasurement.IsEnabled = this.recording != null && message.StartsWith("Frames detected", StringComparison.Ordinal);
            });
            using (var output = System.IO.File.CreateText(temp))
            {
                var startTask = this.start.Task;
                await Task.Run(() => GuidedFrameCapture.RunAsync(game.FileName, output, startTask, progress, source.Token));
            }

            source.Token.ThrowIfCancellationRequested();
            var save = new SaveFileDialog { Filter = "PresentMon CSV|*.csv", FileName = "GameBoost-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
            if (save.ShowDialog(this) == true)
            {
                using var captured = System.IO.File.OpenRead(temp);
                await AtomicFileWriter.SaveExportAsync(save.FileName, captured);
                this.RecorderStatus.Text = "Saved " + save.SafeFileName;
            }
            else this.RecorderStatus.Text = "Capture discarded.";
        }
        catch (OperationCanceledException) { this.RecorderStatus.Text = source.IsCancellationRequested ? "Capture cancelled." : "Game detection timed out."; }
        catch (Exception ex) { this.RecorderStatus.Text = ex.Message; }
        finally
        {
            this.recording = null;
            this.start = null;
            this.StopCapture.IsEnabled = this.StartMeasurement.IsEnabled = false;
            this.Arm.IsEnabled = true;
            try { if (temp != null) System.IO.File.Delete(temp); }
            catch (System.IO.IOException ex) { this.RecorderStatus.Text = ex.Message; }
            if (this.closeAfterCapture) this.Close();
        }
    }

    private readonly CapturePairs pairs = new();
    internal string? RuleTarget { get; private set; }

    private async void ReadActivity(object sender, RoutedEventArgs e)
    {
        if (this.DataContext is not ViewModels.PerformanceViewModel vm) return;
        try { this.Activity.Text = await vm.GetCaptureContextAsync(); }
        catch (Exception ex) { this.Activity.Text = ex.Message; }
    }

    private void AddPair(object sender, RoutedEventArgs e)
    {
        try
        {
            if (this.Matched.IsChecked != true || this.StreamA.SelectedItem is not CaptureResult a || this.StreamB.SelectedItem is not CaptureResult b)
                throw new InvalidOperationException("Choose both streams and confirm matching conditions first.");
            this.PairResult.Text = this.pairs.Add(a, b);
            this.ReviewRule.IsEnabled = this.pairs.Supported;
            this.Matched.IsChecked = false;
        }
        catch (InvalidOperationException ex) { this.PairResult.Text = ex.Message; }
    }

    private void ClearPairs(object sender, RoutedEventArgs e)
    {
        this.pairs.Clear();
        this.PairResult.Text = "";
        this.ReviewRule.IsEnabled = false;
    }

    private void OpenRules(object sender, RoutedEventArgs e)
    {
        this.RuleTarget = this.pairs.Game;
        this.Close();
    }

    public CaptureComparisonWindow()
    {
        this.InitializeComponent();
        this.SourceInitialized += (_, _) => Helpers.DwmHelper.ApplyWindowCaptionTheme(
            this, this.Background is SolidColorBrush b && b.Color.R + b.Color.G + b.Color.B < 384);
    }

    protected override void OnClosed(EventArgs e)
    {
        this.importing?.Cancel();
        base.OnClosed(e);
    }

    private void CancelImport(object sender, RoutedEventArgs e) => this.importing?.Cancel();

    private async void Import(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "PresentMon CSV|*.csv" };
        if (picker.ShowDialog(this) != true) return;
        bool first = sender == this.LoadA;
        var target = first ? this.StreamA : this.StreamB;
        using var source = new CancellationTokenSource();
        this.importing = source;
        this.LoadA.IsEnabled = this.LoadB.IsEnabled = false;
        this.StopImport.IsEnabled = true;
        this.Status.Text = "Reading " + picker.SafeFileName;
        try
        {
            var data = await Task.Run(() => PresentMonCsv.Read(picker.FileName, source.Token));
            source.Token.ThrowIfCancellationRequested();
            this.Matched.IsChecked = false;
            target.ItemsSource = data;
            target.SelectedIndex = data.Length == 1 ? 0 : -1;
            (first ? this.NotesA : this.NotesB).Text = picker.SafeFileName + " · ";
            this.Status.Text = data.Length == 1 ? "" : "Choose a process and swap chain.";
        }
        catch (OperationCanceledException) { this.Status.Text = "Import cancelled."; }
        catch (Exception ex) { this.Status.Text = ex.Message; }
        finally
        {
            this.importing = null;
            this.LoadA.IsEnabled = this.LoadB.IsEnabled = true;
            this.StopImport.IsEnabled = false;
        }
    }

    private void SelectStream(object sender, SelectionChangedEventArgs e)
    {
        var a = this.StreamA.SelectedItem as CaptureResult;
        var b = this.StreamB.SelectedItem as CaptureResult;
        this.MetricsA.Text = a?.Summary;
        this.MetricsB.Text = b?.Summary;
        var max = Math.Max(a?.Peaks.Max() ?? 0, b?.Peaks.Max() ?? 0);
        this.LineA.Points = Points(a, max);
        this.LineB.Points = Points(b, max);
        this.Scale.Text = $"Peak frame intervals · 0–{max:F1} ms · relative frame index · A blue / B orange";
        this.Assessment.Text = a == null || b == null ? ""
            : !string.Equals(a.Stream.Application, b.Stream.Application, StringComparison.OrdinalIgnoreCase) ? "Different games. These runs cannot establish a benefit."
            : $"B − A: median {b.Median - a.Median:+0.00;-0.00;0} ms, P99 {b.P99 - a.P99:+0.00;-0.00;0} ms. Run-to-run variability unknown.";
    }

    private static PointCollection Points(CaptureResult? capture, double max)
        => capture == null ? new() : new(capture.Peaks.Select((v, i) =>
            new System.Windows.Point(i * 479d / Math.Max(1, capture.Peaks.Length - 1), 99 - 98 * v / max)));
}
