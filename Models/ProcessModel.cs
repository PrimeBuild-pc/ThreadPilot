namespace ThreadPilot.Models
{
    using System;
    using System.Diagnostics;
    using CommunityToolkit.Mvvm.ComponentModel;

    public enum ProcessClassification
    {
        ForegroundApp,
        VisibleWindowApp,
        BackgroundUser,
        System,
        ProtectedOrAccessDenied,
        Terminated,
        Unknown,
    }

    public partial class ProcessModel : ObservableObject
    {
        // The name a screen reader gives to this process's row.
        public override string ToString() => this.Name;

        [ObservableProperty]
        private int processId;

        [ObservableProperty]
        private string name = string.Empty;

        [ObservableProperty]
        private string executablePath = string.Empty;

        [ObservableProperty]
        private double? cpuUsage;

        [ObservableProperty]
        private long memoryUsage;

        [ObservableProperty]
        private ProcessPriorityClass priority;

        [ObservableProperty]
        private long processorAffinity;

        [ObservableProperty]
        private IntPtr mainWindowHandle;

        [ObservableProperty]
        private string mainWindowTitle = string.Empty;

        [ObservableProperty]
        private bool hasVisibleWindow;

        /// <summary>Gets or sets a value indicating whether the app runs in the notification area without a window.</summary>
        [ObservableProperty]
        private bool isTrayApp;

        /// <summary>Gets a value indicating whether the "Active apps only" filter shows this process.</summary>
        public bool IsActiveApplication => this.HasVisibleWindow || this.IsTrayApp;

        [ObservableProperty]
        private bool isForeground;

        [ObservableProperty]
        private ProcessClassification classification = ProcessClassification.Unknown;

        [ObservableProperty]
        private bool isIdleServerDisabled;

        [ObservableProperty]
        private bool isRegistryPriorityEnabled;

        internal DateTime? StartTimeUtc { get; set; }

        internal bool IsSameInstance(ProcessModel other) =>
            this.ProcessId == other.ProcessId
            && (this.StartTimeUtc.HasValue && other.StartTimeUtc.HasValue
                ? this.StartTimeUtc == other.StartTimeUtc
                : string.Equals(this.Name, other.Name, StringComparison.OrdinalIgnoreCase));

        public void ForceNotifyProcessorAffinityChanged()
        {
            this.OnPropertyChanged(nameof(this.ProcessorAffinity));
        }
    }
}
