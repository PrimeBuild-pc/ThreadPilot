namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using ThreadPilot.Models;

    public interface IProcessMonitorManagerService : IDisposable
    {
        event EventHandler<ProcessPowerPlanChangeEventArgs>? ProcessPowerPlanChanged;

        event EventHandler<ServiceStatusEventArgs>? ServiceStatusChanged;

        bool IsRunning { get; }

        string Status { get; }

        IEnumerable<ProcessModel> RunningAssociatedProcesses { get; }

        /// <summary>Gets the plan the rules replaced, to go back to without a default plan.</summary>
        ReplacedPowerPlan? ReplacedPlan => null;

        /// <summary>Gets who decided the plan last; null when the plan the rules want could not be put in use.</summary>
        PowerPlanDecision? LastDecision => null;

        /// <summary>Raised on every reevaluation of the plan, also when it does not change. Any thread.</summary>
        event EventHandler? DecisionChanged
        {
            add { }
            remove { }
        }

        Task StartAsync();

        Task StopAsync();

        Task SetAutomationMonitoringEnabledAsync(bool enabled);

        Task EvaluateCurrentProcessesAsync();

        Task ForceDefaultPowerPlanAsync();

        Task<PowerPlanModel?> GetCurrentActivePowerPlanAsync();

        Task RefreshConfigurationAsync();

        void UpdateSettings();
    }

    /// <summary>The rule in charge and its program; both null when no rule is.</summary>
    public sealed record PowerPlanDecision(string? AssociationId, string? ProgramName);

    public class ProcessPowerPlanChangeEventArgs : EventArgs
    {
        public ProcessModel Process { get; }

        public ProcessPowerPlanAssociation Association { get; }

        public PowerPlanModel? PreviousPowerPlan { get; }

        public PowerPlanModel? NewPowerPlan { get; }

        public string Action { get; } // "ProcessStarted", "ProcessStopped", "DefaultRestored"

        public DateTime Timestamp { get; }

        public ProcessPowerPlanChangeEventArgs(
            ProcessModel process,
            ProcessPowerPlanAssociation association,
            PowerPlanModel? previousPowerPlan,
            PowerPlanModel? newPowerPlan,
            string action)
        {
            this.Process = process;
            this.Association = association;
            this.PreviousPowerPlan = previousPowerPlan;
            this.NewPowerPlan = newPowerPlan;
            this.Action = action;
            this.Timestamp = DateTime.Now;
        }
    }

    public class ServiceStatusEventArgs : EventArgs
    {
        public bool IsRunning { get; }

        public string Status { get; }

        public string? Details { get; }

        public Exception? Error { get; }

        public DateTime Timestamp { get; }

        public ServiceStatusEventArgs(bool isRunning, string status, string? details = null, Exception? error = null)
        {
            this.IsRunning = isRunning;
            this.Status = status;
            this.Details = details;
            this.Error = error;
            this.Timestamp = DateTime.Now;
        }
    }
}

