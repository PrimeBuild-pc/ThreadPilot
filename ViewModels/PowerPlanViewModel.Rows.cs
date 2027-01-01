/*
 * ThreadPilot - the rows of the Power plans page.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using CommunityToolkit.Mvvm.ComponentModel;
    using ThreadPilot.Models;
    using ThreadPilot.Views;

    /// <summary>
    /// A plan of Windows, or the row that keeps the history of the deleted ones. Rows are updated in place: replacing them
    /// would take the keyboard focus away.
    /// </summary>
    public sealed partial class PlanRow : ObservableObject, IPlanTimelineRow
    {
        internal PlanRow(string guid) => this.Guid = guid;

        public string Guid { get; }

        public bool IsLost { get; init; }

        /// <summary>Gets or sets the plans of the history this row stands for, when it is the one of the deleted plans.</summary>
        internal IReadOnlySet<string> LostGuids { get; set; } = new HashSet<string>();

        public ObservableCollection<PlanProgram> Programs { get; } = new();

        /// <summary>Gets or sets the rules asking for the plan that the row does not show, by precedence.</summary>
        [ObservableProperty]
        private IReadOnlyList<PlanProgram> others = [];

        [ObservableProperty]
        private PowerPlanModel? plan;

        [ObservableProperty]
        private string name = string.Empty;

        [ObservableProperty]
        private string note = string.Empty;

        [ObservableProperty]
        private bool isActive;

        [ObservableProperty]
        private string moreText = string.Empty;

        [ObservableProperty]
        private bool isAsking;

        [ObservableProperty]
        private string question = string.Empty;

        /// <summary>Gets or sets which preset the plan is: false Anti-stutter, true without C-States, null neither.</summary>
        [ObservableProperty]
        private bool? presetCStatesOff;

        [ObservableProperty]
        private IReadOnlyList<PlanLink> linkChoices = [];

        public bool ShowsLane => !this.IsAsking;

        public bool Owns(string planGuid) => this.IsLost
            ? this.LostGuids.Contains(planGuid)
            : string.Equals(this.Guid, planGuid, StringComparison.OrdinalIgnoreCase);

        public override string ToString() => this.Name;
    }

    /// <summary>A program whose rule asks for a plan.</summary>
    public sealed partial class PlanProgram : ObservableObject
    {
        internal PlanProgram(string ruleId) => this.RuleId = ruleId;

        public string RuleId { get; }

        [ObservableProperty]
        private string name = string.Empty;

        [ObservableProperty]
        private bool isOpen;

        [ObservableProperty]
        private bool isEnabled;

        [ObservableProperty]
        private bool decides;

        [ObservableProperty]
        private string accessibleName = string.Empty;

        public override string ToString() => this.Name;
    }

    /// <summary>A rule that could ask for <see cref="PlanGuid"/> instead of <see cref="CurrentPlan"/>.</summary>
    public sealed record PlanLink(string PlanGuid, string PlanName, string RuleId, string Program, string CurrentPlan);

    /// <summary>A plan that can be added to Windows: a preset of ThreadPilot, or a .pow file.</summary>
    public sealed record PlanAddition(string Name, string Description, bool? CStatesOff, PowerPlanModel? File)
    {
        public bool IsPreset => this.CStatesOff != null;

        public override string ToString() => this.Name;
    }

    /// <summary>One of the three Windows power modes.</summary>
    public sealed partial class PowerModeChoice : ObservableObject
    {
        internal PowerModeChoice(Guid mode) => this.Mode = mode;

        public Guid Mode { get; }

        [ObservableProperty]
        private string name = string.Empty;

        /// <summary>Gets or sets a value indicating whether this is the user's choice.</summary>
        [ObservableProperty]
        private bool isMine;

        /// <summary>Gets or sets a value indicating whether this is the mode in force.</summary>
        [ObservableProperty]
        private bool isEffective;

        /// <summary>Gets or sets what the underline says, for screen readers.</summary>
        [ObservableProperty]
        private string status = string.Empty;

        public override string ToString() => this.Name;
    }
}
