namespace ThreadPilot.Services
{
    using System.Threading.Tasks;

    public interface IElevationService
    {
        bool IsRunningAsAdministrator();

        Task<bool> RequestElevationIfNeeded();

        /// <summary>
        /// Starts this exe again with a UAC prompt, keeping the current arguments. Shows no message and does not close
        /// this instance, so it is safe to call on the UI thread before any window exists.
        /// </summary>
        ElevatedStartResult StartElevatedCopy(params string[] extraArguments);

        Task<bool> RestartWithElevation(string[]? arguments = null);

        bool ValidateElevationForOperation(string operation);

        string GetElevationStatus();
    }
}

