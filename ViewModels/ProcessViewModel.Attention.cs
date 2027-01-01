namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    // The opt-in marker for processes worth checking. It only reads: nothing is stopped, moved or sent anywhere.
    public partial class ProcessViewModel
    {
        private readonly IProcessAttentionService? processAttentionService;
        private readonly IEnhancedLoggingService? attentionLog;
        private Task attentionScan = Task.CompletedTask;

        [ObservableProperty]
        private bool highlightProcessesToCheck;

        partial void OnHighlightProcessesToCheckChanged(bool value)
        {
            UiStateStore.Update(s => s with { HighlightProcessesToCheck = value });
            if (!value)
            {
                foreach (var process in this.Processes)
                {
                    ClearAttention(process);
                }
            }

            this.ScheduleAttentionScan();
        }

        /// <summary>Starts a pass over the list unless one is running or nobody can see the result.</summary>
        internal Task ScheduleAttentionScan()
        {
            if (this.processAttentionService == null || !this.ShouldScanAttention() || !this.attentionScan.IsCompleted)
            {
                return this.attentionScan;
            }

            return this.attentionScan = this.ScanAttentionAsync(this.processAttentionService);
        }

        // A locked list is still on screen, so it is still marked.
        private bool ShouldScanAttention() =>
            this.HighlightProcessesToCheck && this.isProcessViewActive && (!this.isUiRefreshPaused || this.IsProcessListLocked);

        private async Task ScanAttentionAsync(IProcessAttentionService service)
        {
            try
            {
                var processes = this.Processes.ToList();
                var connected = await Task.Run(service.GetProcessIdsWithPublicConnections);
                foreach (var process in processes)
                {
                    if (!this.ShouldScanAttention())
                    {
                        return;
                    }

                    var path = process.ExecutablePath;
                    var isConnected = connected.Contains(process.ProcessId);

                    // One file at a time, off the UI thread.
                    var assessment = await Task.Run(() => service.Evaluate(path, isConnected));
                    if (this.HighlightProcessesToCheck)
                    {
                        this.ApplyAttention(process, assessment);
                    }
                }
            }
            catch (Exception ex)
            {
                this.Logger.LogWarning(ex, "Could not check the processes");
                if (this.attentionLog != null)
                {
                    await this.attentionLog.LogErrorAsync(ex, "ProcessAttentionScan");
                }
            }
        }

        private void ApplyAttention(ProcessModel process, ProcessAttentionAssessment assessment)
        {
            var trusted = IsTrusted(process.ExecutablePath, assessment.Sha256);
            if (trusted || assessment.Reasons == ProcessAttentionReasons.None)
            {
                ClearAttention(process);
                process.IsTrustedFile = trusted;
                return;
            }

            process.IsTrustedFile = false;

            var level = ProcessAttentionRules.LevelOf(assessment.Reasons);
            var heading = level == ProcessAttentionLevel.Warning
                ? this.UiText("ProcessView_AttentionWarning", "Warning")
                : this.UiText("ProcessView_AttentionReview", "To check");
            var lines = Enum.GetValues<ProcessAttentionReasons>()
                .Where(reason => reason != ProcessAttentionReasons.None && assessment.Reasons.HasFlag(reason))
                .Select(this.DescribeAttentionReason);

            process.AttentionText = heading + Environment.NewLine + string.Join(Environment.NewLine, lines);
            process.AttentionLevel = level;
        }

        private string DescribeAttentionReason(ProcessAttentionReasons reason) => reason switch
        {
            ProcessAttentionReasons.SystemNameOutsideItsFolder => this.UiText(
                "ProcessView_AttentionSystemName", "Has the name of a Windows process but runs from another folder."),
            ProcessAttentionReasons.InvalidSignature => this.UiText(
                "ProcessView_AttentionInvalidSignature", "The digital signature is not valid: the file may have been changed."),
            ProcessAttentionReasons.RunsFromRecycleBin => this.UiText(
                "ProcessView_AttentionRecycleBin", "Runs from the Recycle Bin."),
            ProcessAttentionReasons.DoubleExtension => this.UiText(
                "ProcessView_AttentionDoubleExtension", "The file name has two extensions, so it can pass for a document."),
            ProcessAttentionReasons.UnsignedInTemp => this.UiText(
                "ProcessView_AttentionUnsignedTemp", "Has no digital signature and runs from a temporary folder."),
            _ => this.UiText(
                "ProcessView_AttentionUnsignedConnected",
                "Has no digital signature, runs from a folder any user can write to, and is connected to the internet."),
        };

        private static void ClearAttention(ProcessModel process)
        {
            process.AttentionLevel = ProcessAttentionLevel.None;
            process.AttentionText = null;
            process.IsTrustedFile = false;
        }

        private static string TrustKey(string path) => ProcessAttentionRules.NormalizePath(path).ToUpperInvariant();

        private static bool IsTrusted(string path, string? sha256) =>
            sha256 != null
            && UiStateStore.Current.TrustedProcesses?.GetValueOrDefault(TrustKey(path)) == sha256;

        [RelayCommand]
        private void ShowContextAttentionReasons(ProcessModel? process)
        {
            if (process?.AttentionText == null)
            {
                return;
            }

            var note = this.UiText(
                "ProcessView_AttentionDisclaimer",
                "This is not a virus scan: these are only reasons to take a closer look.");
            AppMessageBox.Show(
                $"{process.ExecutablePath}{Environment.NewLine}{Environment.NewLine}{process.AttentionText}{Environment.NewLine}{Environment.NewLine}{note}",
                process.Name);
        }

        [RelayCommand]
        private async Task TrustContextProcess(ProcessModel? process)
        {
            if (process == null || this.processAttentionService is not { } service)
            {
                return;
            }

            var path = process.ExecutablePath;
            var assessment = await Task.Run(() => service.Evaluate(path, true));
            if (assessment.Sha256 == null)
            {
                return;
            }

            // Path and content: a changed file is marked again.
            UiStateStore.Update(s => s with
            {
                TrustedProcesses = new Dictionary<string, string>(s.TrustedProcesses ?? new Dictionary<string, string>())
                {
                    [TrustKey(path)] = assessment.Sha256,
                },
            });

            foreach (var same in this.Processes.Where(p => string.Equals(p.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                ClearAttention(same);
                same.IsTrustedFile = true;
            }

            await this.LogUserActionAsync("ProcessTrusted", Helpers.UiText.Text("Activity_Trusted", "Trusted {0} (SHA-256 {1}).", path, assessment.Sha256));
        }

        [RelayCommand]
        private async Task UntrustContextProcess(ProcessModel? process)
        {
            if (process == null || this.processAttentionService is not { } service)
            {
                return;
            }

            var path = process.ExecutablePath;
            UiStateStore.Update(s =>
            {
                var trusted = new Dictionary<string, string>(s.TrustedProcesses ?? new Dictionary<string, string>());
                trusted.Remove(TrustKey(path));
                return s with { TrustedProcesses = trusted };
            });

            // Mark it again at once, without waiting for the next refresh.
            var connected = await Task.Run(service.GetProcessIdsWithPublicConnections);
            foreach (var same in this.Processes.Where(p => string.Equals(p.ExecutablePath, path, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var isConnected = connected.Contains(same.ProcessId);
                var assessment = await Task.Run(() => service.Evaluate(path, isConnected));
                if (this.HighlightProcessesToCheck)
                {
                    this.ApplyAttention(same, assessment);
                }
            }

            await this.LogUserActionAsync("ProcessUntrusted", Helpers.UiText.Text("Activity_Untrusted", "Stopped trusting {0}.", path));
        }
    }
}
