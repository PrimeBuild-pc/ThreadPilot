namespace ThreadPilot.Models
{
    using System;
    using System.Collections.Generic;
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

    /// <summary>How much a process is worth checking; None unless the user turned the marker on.</summary>
    public enum ProcessAttentionLevel
    {
        None,
        Review,
        Warning,
    }

    public enum ProcessListGroup
    {
        Apps,
        Background,
        Windows,
    }

    /// <summary>A header of the Processes list. One instance per group, so a closed group stays closed.</summary>
    public sealed partial class ProcessGroup : ObservableObject
    {
        [ObservableProperty]
        private bool isExpanded = true;

        private ProcessGroup(ProcessListGroup kind) => this.Kind = kind;

        public static ProcessGroup Apps { get; } = new(ProcessListGroup.Apps);

        public static ProcessGroup Background { get; } = new(ProcessListGroup.Background);

        public static ProcessGroup Windows { get; } = new(ProcessListGroup.Windows);

        public static IReadOnlyList<ProcessGroup> All { get; } = [Apps, Background, Windows];

        public ProcessListGroup Kind { get; }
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
        [NotifyPropertyChangedFor(nameof(ListGroup))]
        private string executablePath = string.Empty;

        [ObservableProperty]
        private double? cpuUsage;

        [ObservableProperty]
        private long memoryUsage;

        /// <summary>Gets or sets the disk and network rates, filled only while the Processes list shows them.</summary>
        [ObservableProperty]
        private ProcessIo? io;

        [ObservableProperty]
        private ProcessPriorityClass priority;

        [ObservableProperty]
        private long processorAffinity;

        /// <summary>Gets or sets the "#RRGGBB" tag of the matching rule or mask; only the list uses it.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasColorTag))]
        private string? tagColor;

        /// <summary>Gets or sets a value indicating whether the tagging rule is enabled.</summary>
        [ObservableProperty]
        private bool tagActive;

        public bool HasColorTag => this.TagColor != null;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(NeedsAttention))]
        private ProcessAttentionLevel attentionLevel;

        /// <summary>Gets or sets the level and the reasons of the marker, in the app's language.</summary>
        [ObservableProperty]
        private string? attentionText;

        /// <summary>Gets or sets a value indicating whether the marker is hidden because the user trusted the file.</summary>
        [ObservableProperty]
        private bool isTrustedFile;

        public bool NeedsAttention => this.AttentionLevel != ProcessAttentionLevel.None;

        [ObservableProperty]
        private IntPtr mainWindowHandle;

        [ObservableProperty]
        private string mainWindowTitle = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ListGroup))]
        private bool hasVisibleWindow;

        /// <summary>Gets or sets a value indicating whether the app runs in the notification area without a window.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ListGroup))]
        private bool isTrayApp;

        /// <summary>Gets a value indicating whether the "Active apps only" filter shows this process.</summary>
        public bool IsActiveApplication => this.HasVisibleWindow || this.IsTrayApp;

        /// <summary>Gets the group of the Processes list this process belongs to.</summary>
        public ProcessListGroup ListGroup =>
            this.IsActiveApplication ? ProcessListGroup.Apps
            : this.Classification is ProcessClassification.System or ProcessClassification.ProtectedOrAccessDenied
                || this.ExecutablePath.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)
                ? ProcessListGroup.Windows
                : ProcessListGroup.Background;

        private static readonly string WindowsFolder =
            Environment.GetFolderPath(Environment.SpecialFolder.Windows) + System.IO.Path.DirectorySeparatorChar;

        [ObservableProperty]
        private bool isForeground;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ListGroup))]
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
