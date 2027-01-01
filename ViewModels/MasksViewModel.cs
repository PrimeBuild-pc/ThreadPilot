namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.ObjectModel;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.ComponentModel;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Helpers;
    using MessageBox = System.Windows.MessageBox;
    using MessageBoxButton = System.Windows.MessageBoxButton;
    using MessageBoxImage = System.Windows.MessageBoxImage;
    using MessageBoxResult = System.Windows.MessageBoxResult;

    public partial class CoreBitViewModel : ObservableObject
    {
        private readonly ObservableCollection<bool> boolMask;
        private readonly int index;

        public int Index => this.index;

        public string Label { get; }

        public bool IsSelected
        {
            get => this.index < this.boolMask.Count && this.boolMask[this.index];
            set
            {
                if (this.index < this.boolMask.Count && this.boolMask[this.index] != value)
                {
                    this.boolMask[this.index] = value;
                    this.OnPropertyChanged();
                }
            }
        }

        public CoreBitViewModel(ObservableCollection<bool> boolMask, int index, string? label = null)
        {
            this.boolMask = boolMask;
            this.index = index;
            this.Label = string.IsNullOrEmpty(label) ? $"CPU {index}" : label;
        }

        public override string ToString() => this.Label;
    }

    public partial class MasksViewModel : ObservableObject
    {
        private readonly ICoreMaskService coreMaskService;
        private readonly ICpuTopologyService cpuTopologyService;
        private readonly ILogger<MasksViewModel> logger;

        [ObservableProperty]
        private ObservableCollection<CoreMask> coreMasks = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanDeleteMask))]
        [NotifyPropertyChangedFor(nameof(CanDuplicateMask))]
        private CoreMask? selectedCoreMask;

        [ObservableProperty]
        private string statusMessage = string.Empty;

        [ObservableProperty]
        private ObservableCollection<CoreBitViewModel> coreBits = new();

        public bool CanDeleteMask => this.SelectedCoreMask != null && this.SelectedCoreMask.Name != "All Cores";

        public bool CanDuplicateMask => this.SelectedCoreMask != null;

        public MasksViewModel(
            ICoreMaskService coreMaskService,
            ICpuTopologyService cpuTopologyService,
            ILogger<MasksViewModel> logger,
            ILocalizationService? localizationService = null)
        {
            this.coreMaskService = coreMaskService ?? throw new ArgumentNullException(nameof(coreMaskService));
            this.cpuTopologyService = cpuTopologyService ?? throw new ArgumentNullException(nameof(cpuTopologyService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));

            if (localizationService != null)
            {
                localizationService.LanguageChanged += (_, _) =>
                {
                    this.UpdateSelectionStatus();
                    this.UpdateTopologyReviewMessage();
                };
            }

            // Initialize
            _ = this.InitializeAsync();
        }

        [ObservableProperty]
        private string topologyReviewMessage = string.Empty;

        private async Task InitializeAsync()
        {
            try
            {
                await this.coreMaskService.InitializeAsync();

                // The CPU labels come from the topology, which may not be detected yet (cached afterwards).
                await this.cpuTopologyService.DetectTopologyAsync();

                // Link to the service's collection
                this.CoreMasks = this.coreMaskService.AvailableMasks;

                // Select the default mask
                this.SelectedCoreMask = this.coreMaskService.DefaultMask;

                this.UpdateTopologyReviewMessage();

                this.logger.LogInformation("MasksViewModel initialized with {Count} masks", this.CoreMasks.Count);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to initialize MasksViewModel");
                this.StatusMessage = UiText.Text("Msg_Masks_ErrorInitializingMasks", "Error initializing masks: {0}", ex.Message);
            }
        }

        [RelayCommand]
        private async Task CreateMask()
        {
            try
            {
                var coreCount = Environment.ProcessorCount;
                var newMask = new CoreMask
                {
                    Name = "New Mask",
                    Description = $"Created at {DateTime.Now:HH:mm:ss}",
                };

                // Initialize with all cores enabled
                for (int i = 0; i < coreCount; i++)
                {
                    newMask.BoolMask.Add(true);
                }

                this.CoreMasks.Add(newMask);
                this.SelectedCoreMask = newMask;

                await this.coreMaskService.SaveMasksAsync();

                this.StatusMessage = UiText.Text("Msg_Masks_CreatedMask", "Created mask '{0}'", newMask.Name);
                this.logger.LogInformation("Created new mask '{Name}'", newMask.Name);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to create mask");
                this.StatusMessage = UiText.Text("Msg_Masks_ErrorCreatingMask", "Error creating mask: {0}", ex.Message);
                ThreadPilot.Helpers.AppMessageBox.Show(UiText.Text("Msg_Masks_FailedToCreateMask", "Failed to create mask: {0}", ex.Message), UiText.Text("Msg_Masks_Error", "Error"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        [RelayCommand(CanExecute = nameof(CanDeleteMask))]
        private async Task DeleteMask()
        {
            if (this.SelectedCoreMask == null)
            {
                return;
            }

            try
            {
                var maskId = this.SelectedCoreMask.Id;
                var maskName = this.SelectedCoreMask.Name;

                // 1. Check if mask is the "All Cores" baseline (cannot be deleted)
                if (maskName == "All Cores")
                {
                    ThreadPilot.Helpers.AppMessageBox.Show(
                        UiText.Text("Msg_Masks_TheAllCoresMaskIs", "The 'All Cores' mask is the baseline mask and cannot be deleted.") + "\n\n" +
                        UiText.Text("Msg_Masks_ThisMaskIsRequiredAs", "This mask is required as the default fallback for all processes."),
                        UiText.Text("Msg_Masks_CannotDeleteBaselineMask", "Cannot Delete Baseline Mask"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                // 2. Check if mask is actively applied to running processes
                bool isActivelyApplied = await this.coreMaskService.IsMaskActivelyAppliedAsync(maskId);
                if (isActivelyApplied)
                {
                    ThreadPilot.Helpers.AppMessageBox.Show(
                        UiText.Text("Msg_Masks_TheMaskIsCurrentlyApplied", "The mask '{0}' is currently applied to one or more running processes.", maskName) + "\n\n" +
                        UiText.Text("Msg_Masks_YouMustChangeTheMask", "You must change the mask on those processes before deleting this mask.") + "\n\n" +
                        UiText.Text("Msg_Masks_GoToTheProcessesTab", "Go to the Processes tab to change the affinity of the affected processes."),
                        UiText.Text("Msg_Masks_MaskInUse", "Mask In Use"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                // 3. Check if mask is referenced by profiles/rules (not actively applied)
                var referencingProfiles = (await this.coreMaskService.GetProfilesReferencingMaskAsync(maskId)).ToList();
                if (referencingProfiles.Any())
                {
                    var profileList = string.Join("\n  - ", referencingProfiles.Take(10));
                    if (referencingProfiles.Count > 10)
                    {
                        profileList += $"\n  ... and {referencingProfiles.Count - 10} more";
                    }

                    var result = ThreadPilot.Helpers.AppMessageBox.Show(
                        UiText.Text("Msg_Masks_TheMaskIsReferencedBy", "The mask '{0}' is referenced by the following profiles/rules:", maskName) + "\n\n" +
                        $"  - {profileList}\n\n" +
                        UiText.Text("Msg_Masks_IfYouDeleteThisMask", "If you delete this mask, these profiles will be updated to use the 'All Cores' mask instead.") + "\n\n" +
                        UiText.Text("Msg_Masks_DoYouWantToContinue", "Do you want to continue?"),
                        UiText.Text("Msg_Masks_MaskReferencedByProfiles", "Mask Referenced by Profiles"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (result != MessageBoxResult.Yes)
                    {
                        return;
                    }

                    // Update all referencing profiles to use "All Cores"
                    await this.coreMaskService.UpdateProfilesToDefaultMaskAsync(maskId);
                    this.StatusMessage = UiText.Text("Msg_Masks_UpdatedProfileSToUse", "Updated {0} profile(s) to use 'All Cores' mask", referencingProfiles.Count);
                }
                else
                {
                    // Simple confirmation
                    var result = ThreadPilot.Helpers.AppMessageBox.Show(
                        UiText.Text("Msg_Masks_AreYouSureYouWant", "Are you sure you want to delete the mask '{0}'?", maskName),
                        UiText.Text("Msg_Masks_ConfirmDelete", "Confirm Delete"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (result != MessageBoxResult.Yes)
                    {
                        return;
                    }
                }

                // 4. Delete the mask
                await this.coreMaskService.DeleteMaskAsync(maskId);
                this.SelectedCoreMask = this.CoreMasks.FirstOrDefault();

                this.StatusMessage = UiText.Text("Msg_Masks_DeletedMask", "Deleted mask '{0}'", maskName);
                this.logger.LogInformation("Deleted mask '{Name}'", maskName);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to delete mask");
                this.StatusMessage = UiText.Text("Msg_Masks_ErrorDeletingMask", "Error deleting mask: {0}", ex.Message);
                ThreadPilot.Helpers.AppMessageBox.Show(UiText.Text("Msg_Masks_FailedToDeleteMask", "Failed to delete mask: {0}", ex.Message), UiText.Text("Msg_Masks_Error", "Error"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        [RelayCommand(CanExecute = nameof(CanDuplicateMask))]
        private async Task DuplicateMask()
        {
            if (this.SelectedCoreMask == null)
            {
                return;
            }

            try
            {
                var cloned = this.SelectedCoreMask.Clone();
                this.CoreMasks.Add(cloned);
                this.SelectedCoreMask = cloned;

                await this.coreMaskService.SaveMasksAsync();

                this.StatusMessage = UiText.Text("Msg_Masks_DuplicatedMask", "Duplicated mask '{0}'", cloned.Name);
                this.logger.LogInformation("Duplicated mask to '{Name}'", cloned.Name);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to duplicate mask");
                this.StatusMessage = UiText.Text("Msg_Masks_ErrorDuplicatingMask", "Error duplicating mask: {0}", ex.Message);
                ThreadPilot.Helpers.AppMessageBox.Show(UiText.Text("Msg_Masks_FailedToDuplicateMask", "Failed to duplicate mask: {0}", ex.Message), UiText.Text("Msg_Masks_Error", "Error"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task SaveCurrentMaskAsync()
        {
            if (this.SelectedCoreMask == null)
            {
                return;
            }

            try
            {
                await this.coreMaskService.UpdateMaskAsync(this.SelectedCoreMask);
                this.logger.LogDebug("Saved mask '{Name}'", this.SelectedCoreMask.Name);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to save mask");
            }
        }

        partial void OnSelectedCoreMaskChanged(CoreMask? oldValue, CoreMask? newValue)
        {
            // Unsubscribe from old mask
            if (oldValue != null)
            {
                oldValue.PropertyChanged -= OnMaskPropertyChanged;
                oldValue.BoolMask.CollectionChanged -= OnBoolMaskCollectionChanged;
            }

            // Subscribe to new mask
            if (newValue != null)
            {
                newValue.PropertyChanged += OnMaskPropertyChanged;
                newValue.BoolMask.CollectionChanged += OnBoolMaskCollectionChanged;

                // Rebuild CoreBits collection to match CPUSetSetter pattern
                RebuildCoreBits();
            }
            else
            {
                CoreBits.Clear();
            }

            this.UpdateSelectionStatus();
            RefreshCommandStates();
        }

        private void RebuildCoreBits()
        {
            this.CoreBits.Clear();

            if (this.SelectedCoreMask == null)
            {
                return;
            }

            var cores = this.cpuTopologyService.CurrentTopology?.LogicalCores;
            for (int i = 0; i < this.SelectedCoreMask.BoolMask.Count; i++)
            {
                var label = cores?.FirstOrDefault(c => c.LogicalCoreId == i)?.Label;
                this.CoreBits.Add(new CoreBitViewModel(this.SelectedCoreMask.BoolMask, i, label));
            }
        }

        private void UpdateTopologyReviewMessage()
        {
            // Custom masks built for a different CPU are resized automatically where that is
            // unambiguous. What lands here is what ThreadPilot refused to decide: a mask that
            // would be left selecting nothing, or one an automation rule is using, where a
            // silent resize would quietly change what that rule does.
            var needingReview = this.coreMaskService.MasksNeedingTopologyReview;
            this.TopologyReviewMessage = needingReview.Count == 0
                ? string.Empty
                : UiText.Text("Msg_Masks_ThisCpuHasADifferent", "This CPU has a different number of logical processors than when these custom masks were made, and ThreadPilot did not change them on its own - either an automation rule is using them, or they would be left selecting no CPU that still exists: {0}. Open each one, check the cores, and save it again.", string.Join(", ", needingReview));
        }

        private void UpdateSelectionStatus()
        {
            this.StatusMessage = this.SelectedCoreMask == null
                ? string.Empty
                : UiText.Text("Msg_Masks_OfCoresSelected", "{0} of {1} cores selected", this.SelectedCoreMask.SelectedCoreCount, this.SelectedCoreMask.BoolMask.Count);
        }

        private void OnBoolMaskCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            TaskSafety.FireAndForget(this.OnBoolMaskCollectionChangedAsync(), ex =>
            {
                this.logger.LogWarning(ex, "Failed to handle mask collection change");
            });
        }

        private async Task OnBoolMaskCollectionChangedAsync()
        {
            // Auto-save when BoolMask changes (like CPUSetSetter's auto-save pattern)
            await this.SaveCurrentMaskAsync();

            // Update status to show real-time changes
            this.UpdateSelectionStatus();
        }

        private void OnMaskPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            TaskSafety.FireAndForget(this.OnMaskPropertyChangedAsync(e), ex =>
            {
                this.logger.LogWarning(ex, "Failed to handle mask property change");
            });
        }

        private async Task OnMaskPropertyChangedAsync(System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CoreMask.Name) ||
                e.PropertyName == nameof(CoreMask.Description) ||
                e.PropertyName == nameof(CoreMask.IsDefault) ||
                e.PropertyName == nameof(CoreMask.IsEnabled) ||
                e.PropertyName == nameof(CoreMask.Color))
            {
                await this.SaveCurrentMaskAsync();
            }

            if (e.PropertyName == nameof(CoreMask.Name))
            {
                // CanDeleteMask depends on the name (e.g., "All Cores")
                this.RefreshCommandStates();
            }
        }

        private void RefreshCommandStates()
        {
            this.DeleteMaskCommand.NotifyCanExecuteChanged();
            this.DuplicateMaskCommand.NotifyCanExecuteChanged();
        }
    }
}

