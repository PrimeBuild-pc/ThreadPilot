namespace ThreadPilot.Models
{
    using CommunityToolkit.Mvvm.ComponentModel;

    public partial class PowerPlanModel : ObservableObject
    {
        // The name a screen reader gives to this plan in a list.
        public override string ToString() => this.Name;

        [ObservableProperty]
        private string guid = string.Empty;

        [ObservableProperty]
        private string name = string.Empty;

        [ObservableProperty]
        private string description = string.Empty;

        [ObservableProperty]
        private bool isActive;

        [ObservableProperty]
        private bool isCustomPlan;

        [ObservableProperty]
        private string filePath = string.Empty;
    }
}
