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

    // Ctrl+Alt+F9 lets a fullscreen game keep focus: switching to this window minimizes exclusive fullscreen.
    private const int StartHotkey = 0x5450;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint modifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hWnd, int id);

    private nint HotkeyHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam == StartHotkey && this.StartMeasurement.IsEnabled)
        {
            this.StartSegment(this, new RoutedEventArgs());
            System.Media.SystemSounds.Asterisk.Play();
            handled = true;
        }
        return 0;
    }

    private void StartSegment(object sender, RoutedEventArgs e)
    {
        this.start?.TrySetResult();
        this.StartMeasurement.IsEnabled = false;
    }

    private void CancelCapture(object sender, RoutedEventArgs e) => this.recording?.Cancel();

    private async void ArmGame(object sender, RoutedEventArgs e)
    {
        var game = new OpenFileDialog { Filter = Helpers.UiText.Get("CaptureComparison_GameFilter") + "|*.exe" };
        if (game.ShowDialog(this) != true) return;
        using var source = new CancellationTokenSource();
        this.recording = source;
        this.start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        this.Arm.IsEnabled = false;
        this.StopCapture.IsEnabled = true;
        string? temp = null;
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var hotkey = RegisterHotKey(handle, StartHotkey, 0x4003, 0x78); // MOD_NOREPEAT | Ctrl | Alt, VK_F9
        try
        {
            temp = System.IO.Path.GetTempFileName();
            var progress = new Progress<string>(message =>
            {
                this.StartMeasurement.IsEnabled = this.recording != null && message.StartsWith("Frames detected", StringComparison.Ordinal);
                this.RecorderStatus.Text = hotkey && this.StartMeasurement.IsEnabled ? message + " " + Helpers.UiText.Get("CaptureComparison_Hotkey") : message;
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
                this.RecorderStatus.Text = Helpers.UiText.Get("CaptureComparison_Saved", save.SafeFileName);
            }
            else this.RecorderStatus.Text = Helpers.UiText.Get("CaptureComparison_Discarded");
        }
        catch (OperationCanceledException) { this.RecorderStatus.Text = source.IsCancellationRequested ? Helpers.UiText.Get("CaptureComparison_Cancelled") : Helpers.UiText.Get("CaptureComparison_DetectionTimeout"); }
        catch (Exception ex) { this.RecorderStatus.Text = ex.Message; }
        finally
        {
            if (hotkey) UnregisterHotKey(handle, StartHotkey);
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
                throw new InvalidOperationException(Helpers.UiText.Get("CaptureComparison_ChooseBoth"));
            this.PairResult.Text = Localize(this.pairs.Add(a, b));
            this.ReviewRule.IsEnabled = this.pairs.Supported;
            this.Matched.IsChecked = false;
        }
        catch (InvalidOperationException ex) { this.PairResult.Text = Helpers.UiText.Get(ex.Message); }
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
        this.SourceInitialized += (_, _) =>
        {
            Helpers.DwmHelper.ApplyWindowCaptionTheme(this, this.Background is SolidColorBrush b && b.Color.R + b.Color.G + b.Color.B < 384);
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle).AddHook(this.HotkeyHook);
        };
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
        this.Status.Text = Helpers.UiText.Get("CaptureComparison_Reading", picker.SafeFileName);
        try
        {
            var data = await Task.Run(() => PresentMonCsv.Read(picker.FileName, source.Token));
            source.Token.ThrowIfCancellationRequested();
            this.Matched.IsChecked = false;
            target.ItemsSource = data;
            target.SelectedIndex = data.Length == 1 ? 0 : -1;
            (first ? this.NotesA : this.NotesB).Text = picker.SafeFileName + " · ";
            this.Status.Text = data.Length == 1 ? "" : Helpers.UiText.Get("CaptureComparison_ChooseStream");
        }
        catch (OperationCanceledException) { this.Status.Text = Helpers.UiText.Get("CaptureComparison_ImportCancelled"); }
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
        this.MetricsA.Text = Summary(a);
        this.MetricsB.Text = Summary(b);
        var max = Math.Max(a?.Peaks.Max() ?? 0, b?.Peaks.Max() ?? 0);
        this.LineA.Points = Points(a, max);
        this.LineB.Points = Points(b, max);
        this.Scale.Text = Helpers.UiText.Get("CaptureComparison_Scale", max);
        this.Assessment.Text = a == null || b == null ? ""
            : !string.Equals(a.Stream.Application, b.Stream.Application, StringComparison.OrdinalIgnoreCase) ? Helpers.UiText.Get("CaptureComparison_DifferentGames")
            : Helpers.UiText.Get("CaptureComparison_Delta", b.Median - a.Median, b.P99 - a.P99);
    }

    private static string? Summary(CaptureResult? c) => c == null ? null
        : Helpers.UiText.Get("CaptureComparison_Summary", c.Count, c.Seconds, c.Median, c.P99, c.Count / c.Seconds, c.SpikesPerMinute)
        + " · " + (c.Dropped.HasValue ? Helpers.UiText.Get("CaptureComparison_Dropped", c.Count - c.Dropped, c.Dropped) : Helpers.UiText.Get("CaptureComparison_DroppedUnknown"))
        + (c.Seconds < 29.9 ? " · " + Helpers.UiText.Get("CaptureComparison_ShortSample") : "");

    private static string Localize(PairsVerdict v) => Helpers.UiText.Get("CaptureComparison_PairResult", v.Count, v.AMin, v.AMax, v.BMin, v.BMax,
        v.Winner == null ? Helpers.UiText.Get("CaptureComparison_PairInconclusive") : Helpers.UiText.Get("CaptureComparison_PairWinner", v.Winner));

    private static PointCollection Points(CaptureResult? capture, double max)
        => capture == null ? new() : new(capture.Peaks.Select((v, i) =>
            new System.Windows.Point(i * 479d / Math.Max(1, capture.Peaks.Length - 1), 99 - 98 * v / max)));
}
