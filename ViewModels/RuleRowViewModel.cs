/*
 * ThreadPilot - one row of the rules page: what is saved, what the user is changing and what the row says. The same
 * object stays for as long as its rules exist, so that the open row and the keyboard focus survive every reload.
 */
namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using System.Linq;
    using CommunityToolkit.Mvvm.ComponentModel;
    using ThreadPilot.Models;

    /// <summary>One of the ready-made core choices of the open row.</summary>
    public sealed partial class PresetChoice(string name, IReadOnlyList<int> cores) : ObservableObject
    {
        [ObservableProperty]
        private bool isCurrent;

        [ObservableProperty]
        private string name = name;

        public IReadOnlyList<int> Cores { get; } = cores;

        // Screen readers name the list item after it.
        public override string ToString() => this.Name;
    }

    public sealed class RuleRowViewModel : ObservableObject
    {
        private bool isMoreOpen;

        public const string NoneChoice = "None";

        private readonly Action<RuleRowViewModel> edited;

        internal RuleRowViewModel(RuleRowData data, RuleValues values, Action<RuleRowViewModel> edited)
        {
            this.Data = data;
            this.Saved = values;
            this.Draft = values;
            this.edited = edited;
        }

        public RuleRowData Data { get; internal set; }

        public RuleValues Saved { get; internal set; }

        public RuleValues Draft { get; internal set; }

        public bool IsNew => !this.Data.IsStored;

        public bool IsAllGames => this.Data.IsAllGames;

        public bool IsDirty => this.IsNew || !this.Draft.Same(this.Saved);

        public bool IsOpen { get; internal set; }

        /// <summary>Gets or sets a value indicating whether the open row shows every option.</summary>
        public bool IsMoreOpen
        {
            get => this.isMoreOpen;
            set => this.SetProperty(ref this.isMoreOpen, value);
        }

        /// <summary>Gets the ready-made core choices; the same list for the life of the row, so the buttons stay.</summary>
        public ObservableCollection<PresetChoice> Presets { get; } = new();

        public bool CanSave => this.IsDirty && this.Draft.Cores is not { Count: 0 };

        public string MoveAboveText { get; internal set; } = string.Empty;

        public string SayText { get; internal set; } = string.Empty;

        public bool HasPath => this.Draft.Path.Length > 0;

        public string Name { get; internal set; } = string.Empty;

        // The switch is saved at once, so it shows what is stored, except on a row that is not saved yet.
        public bool IsOn => this.IsNew ? this.Draft.IsEnabled : this.Saved.IsEnabled;

        public bool IsRunning { get; internal set; }

        /// <summary>Gets a value indicating whether the rule is in effect now: the only case the page shows in blue.</summary>
        public bool IsLive { get; internal set; }

        public bool IsError { get; internal set; }

        public bool IsCoresLive { get; internal set; }

        public bool IsDeciding { get; internal set; }

        public string StateText { get; internal set; } = string.Empty;

        public string StateNote { get; internal set; } = string.Empty;

        public string? StateDetails { get; internal set; }

        public string PlanText { get; internal set; } = string.Empty;

        public string PlanCaption { get; internal set; } = string.Empty;

        public string ModeCaption { get; internal set; } = string.Empty;

        public string PriorityText { get; internal set; } = string.Empty;

        public string PriorityCaption { get; internal set; } = string.Empty;

        public string CoresText { get; internal set; } = string.Empty;

        /// <summary>Gets the precedence, from 1; 0 for rows without a plan.</summary>
        public int Position { get; internal set; }

        /// <summary>Gets the name of the open program above this one that decides instead; null when none does.</summary>
        public string? Blocker { get; internal set; }

        public string BlockerText { get; internal set; } = string.Empty;

        public string OverriddenText { get; internal set; } = string.Empty;

        public string UpdatedText { get; internal set; } = string.Empty;

        public string AccessibleName { get; internal set; } = string.Empty;

        public bool CanApplyNow => this.Data.Rule != null && this.IsOn && this.IsRunning && !this.IsDirty;

        /// <summary>Gets what the row shows: closed, what is saved; open or new, what is being typed.</summary>
        public RuleValues Shown => this.IsOpen || this.IsNew ? this.Draft : this.Saved;

        public IReadOnlyList<int>? Cores => this.Shown.Cores;

        public IReadOnlyList<int>? SavedCores => this.IsDirty && !this.IsNew ? this.Saved.Cores : null;

        public bool HasPlan => this.Draft.PlanGuid != null;

        public bool ShowsPlan => this.Shown.PlanGuid != null;

        public bool HasWindowsPriorityWarning => this.Draft.Priority != null && this.Draft.Timing == PriorityTiming.ByWindows;

        public bool IsUnderLoad => this.Draft.Timing == PriorityTiming.UnderLoad;

        public bool CanRecheck => this.Draft.Assignment == CpuAssignmentMode.AffinityMask && this.Draft.Cores is { Count: > 0 } cores && cores.Count <= 64 && cores[^1] < 64;

        // The drop-downs select by value, and null selects nothing: "not set" has a value of its own.
        public string PlanChoice
        {
            get => this.Draft.PlanGuid ?? string.Empty;
            set => this.Edit(value, (values, chosen) => values with { PlanGuid = chosen.Length == 0 ? null : chosen });
        }

        public string ModeChoice
        {
            get => this.Draft.PowerModeGuid ?? string.Empty;
            set => this.Edit(value, (values, chosen) => values with { PowerModeGuid = chosen.Length == 0 ? null : chosen });
        }

        // Null: the list does not offer the priority the rule has (RealTime), and it stays.
        public string? PriorityChoice
        {
            get => this.Draft.Priority == ProcessPriorityClass.RealTime ? null : this.Draft.Priority?.ToString() ?? NoneChoice;
            set => this.Edit(value, (values, chosen) => values with { Priority = Parse<ProcessPriorityClass>(chosen) });
        }

        public int TimingIndex
        {
            get => (int)this.Draft.Timing;
            set => this.Index(value, (values, index) => values with { Timing = (PriorityTiming)index });
        }

        public int LoadPercent
        {
            get => this.Draft.LoadPercent;
            set => this.Edit(values => values with { LoadPercent = value });
        }

        public int LoadSeconds
        {
            get => this.Draft.LoadSeconds;
            set => this.Edit(values => values with { LoadSeconds = value });
        }

        public int LoadModeIndex
        {
            get => this.Draft.LoadPreview ? 0 : 1;
            set => this.Index(value, (values, index) => values with { LoadPreview = index == 0 });
        }

        public string MemoryChoice
        {
            get => this.Draft.MemoryPriority?.ToString() ?? NoneChoice;
            set => this.Edit(value, (values, chosen) => values with { MemoryPriority = Parse<ProcessMemoryPriority>(chosen) });
        }

        public string IoChoice
        {
            get => this.Draft.IoPriority?.ToString() ?? NoneChoice;
            set => this.Edit(value, (values, chosen) => values with { IoPriority = Parse<ProcessIoPriority>(chosen) });
        }

        public string EfficiencyChoice
        {
            get => this.Draft.EfficiencyMode?.ToString() ?? NoneChoice;
            set => this.Edit(value, (values, chosen) => values with { EfficiencyMode = Parse<ProcessEfficiencyMode>(chosen) });
        }

        public string AssignmentChoice
        {
            get => this.Draft.Assignment.ToString();
            set => this.Edit(value, (values, chosen) => values with { Assignment = Parse<CpuAssignmentMode>(chosen) ?? values.Assignment });
        }

        public int RecheckSeconds
        {
            get => this.Draft.RecheckSeconds;
            set => this.Edit(values => values with { RecheckSeconds = value });
        }

        public int SleepIndex
        {
            get => this.Draft.KeepAwake ? 1 : 0;
            set => this.Index(value, (values, index) => values with { KeepAwake = index == 1 });
        }

        public int ScopeIndex
        {
            get => this.Draft.MatchByPath ? 1 : 0;
            set => this.Index(value, (values, index) => values with { MatchByPath = index == 1 });
        }

        public string ProgramName
        {
            get => this.Draft.Name;
            set => this.Edit(values => values with { Name = value });
        }

        /// <summary>Forgets the chosen file: the program is matched by its name again.</summary>
        public void ClearPath() => this.Edit(values => values with { Path = string.Empty, MatchByPath = false });

        public string ProgramPath
        {
            get => this.Draft.Path;
            set => this.Edit(values => values with { Path = value });
        }

        public string? Color
        {
            get => this.Draft.Color;
            set => this.Edit(values => values with { Color = value });
        }

        public string Note
        {
            get => this.Draft.Note;
            set => this.Edit(values => values with { Note = value ?? string.Empty });
        }

        /// <summary>Gets a value indicating whether a power mode can be chosen: it goes with a plan.</summary>
        public bool CanChooseMode => this.Draft.PlanGuid != null;

        /// <summary>Gets a value indicating whether the saved cores were chosen on another CPU.</summary>
        public bool NeedsCoreReview { get; internal set; }

        /// <summary>A core choice made by the user: on a rule from another CPU, the same cores count as a change.</summary>
        public void ChooseCores(IReadOnlyList<int> cores) =>
            this.Edit(values => values with { Cores = cores, CoresConfirmed = this.NeedsCoreReview });

        public void Edit(Func<RuleValues, RuleValues> change)
        {
            var draft = change(this.Draft);
            if (!draft.Same(this.Draft))
            {
                this.Draft = draft;
                this.edited(this);
            }
        }

        // Screen readers name list items with ToString.
        public override string ToString() => this.AccessibleName;

        /// <summary>Takes newly read rules: what the user changed stays, the rest follows the files.</summary>
        internal void Load(RuleRowData data, RuleValues values)
        {
            var draft = values;
            if (!this.Draft.Same(this.Saved))
            {
                draft = values with { };
                foreach (var property in typeof(RuleValues).GetProperties())
                {
                    var typed = property.GetValue(this.Draft);
                    var changed = property.Name == nameof(RuleValues.Cores)
                        ? !RuleValues.SameCores(this.Saved.Cores, this.Draft.Cores)
                        : !Equals(property.GetValue(this.Saved), typed);
                    if (changed)
                    {
                        property.SetValue(draft, typed);
                    }
                }
            }

            this.Data = data;
            this.Saved = values;
            this.Draft = draft;
        }

        /// <summary>Takes over what was typed in a row that is now part of this one.</summary>
        internal void Take(RuleRowViewModel other)
        {
            var draft = this.Draft with { };
            foreach (var property in typeof(RuleValues).GetProperties().Where(p => p.Name != nameof(RuleValues.IsEnabled)))
            {
                var typed = property.GetValue(other.Draft);
                if (!Equals(property.GetValue(other.Saved), typed) && Equals(property.GetValue(this.Draft), property.GetValue(this.Saved)))
                {
                    property.SetValue(draft, typed);
                }
            }

            this.Draft = draft;
        }

        /// <summary>Tells the view to read the row again; the row itself stays.</summary>
        internal void Refresh() => this.OnPropertyChanged(string.Empty);

        private static T? Parse<T>(string choice)
            where T : struct, Enum => Enum.TryParse<T>(choice, out var value) ? value : null;

        private void Index(int index, Func<RuleValues, int, RuleValues> change)
        {
            if (index >= 0)
            {
                this.Edit(values => change(values, index));
            }
        }

        // A drop-down writes null when its entries change: that is not a choice.
        private void Edit(string? chosen, Func<RuleValues, string, RuleValues> change)
        {
            if (chosen != null)
            {
                this.Edit(values => change(values, chosen));
            }
        }
    }
}
