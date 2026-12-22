namespace ThreadPilot.Services
{
    using System.Diagnostics;
    using ThreadPilot.Helpers;

    internal static class ProcessOperationUserMessages
    {
        public static string AccessDenied =>
            UiText.Text("Msg_ProcessOperationUserMessages_WindowsDeniedThisChangeThe", "Windows denied this change. The process may require administrator rights or may be protected.");

        public static string AntiCheatProtectedLikely =>
            UiText.Text("Msg_ProcessOperationUserMessages_TheProcessAppearsProtectedBy", "The process appears protected by anti-cheat or process protection. ThreadPilot will not try to bypass it.");

        public static string AdminClarification =>
            UiText.Text("Msg_ProcessOperationUserMessages_AdministratorModeMayHelpWith", "Administrator mode may help with normal permission issues, but cannot bypass anti-cheat or protected process restrictions.");

        public static string LegacyFallbackBlocked =>
            UiText.Text("Msg_ProcessOperationUserMessages_ThisCpuSelectionCannotBe", "This CPU selection cannot be safely represented by legacy affinity APIs on this topology. CPU Sets are required for this selection.");

        public static string InvalidTopology =>
            UiText.Text("Msg_ProcessOperationUserMessages_ThisCpuSelectionDoesNot", "This CPU selection does not match the current CPU topology. Review or recreate the preset.");

        public static string ProcessExited =>
            UiText.Text("Msg_ProcessOperationUserMessages_TheProcessExitedBeforeThreadpilot", "The process exited before ThreadPilot could apply the change.");

        public static string CpuSetsApplied =>
            UiText.Text("Msg_ProcessOperationUserMessages_CpuSetsAssignmentAppliedThis", "CPU Sets assignment applied. This is a soft scheduling preference: the affinity mask shown in Task Manager stays unchanged. Use the Affinity Mask mode for a hard, visible restriction.");

        public static string CpuSetsUnavailable =>
            UiText.Text("Msg_ProcessOperationUserMessages_WindowsCpuSetsAreUnavailable", "Windows CPU Sets are unavailable or rejected this selection. ThreadPilot will use a safe fallback only when possible.");

        public static string ProcessRestartRequired =>
            UiText.Text("Msg_ProcessOperationUserMessages_ThisProcessHasAConflicting", "This process has a conflicting hard affinity. Restart it before applying a soft CPU assignment; ThreadPilot will not widen external restrictions automatically.");

        public static string HighPriorityWarning =>
            UiText.Text("Msg_ProcessOperationUserMessages_HighPriorityCanImproveResponsiveness", "High priority can improve responsiveness for some workloads but may reduce system responsiveness.");

        public static string RealtimePriorityBlocked =>
            UiText.Text("Msg_ProcessOperationUserMessages_RealtimePriorityIsBlockedBy", "Realtime priority is blocked by ThreadPilot because it can make Windows unstable or unresponsive.");

        public static string PersistentLaunchTimePriorityNotice =>
            UiText.Text("Msg_ProcessOperationUserMessages_PersistentLaunchTimePriorityMay", "Persistent launch-time priority may be supported for normal processes, but it does not bypass protected process or anti-cheat restrictions.");

        public static string PersistentRulesDescription =>
            UiText.Text("Msg_ProcessOperationUserMessages_AppliesSavedRulesWhenA", "Applies saved rules when a matching process starts. Some protected or anti-cheat processes may reject changes. Administrator mode can help with normal permission issues but cannot bypass protection.");

        public static string PersistentRulesProtectedProcessWarning =>
            UiText.Text("Msg_ProcessOperationUserMessages_TheProcessAppearsProtectedBy2", "The process appears protected by anti-cheat or process protection. ThreadPilot will not try to override it.");
    }

    internal static class ProcessPriorityGuardrails
    {
        public static string? GetWarning(ProcessPriorityClass priority) =>
            priority == ProcessPriorityClass.High
                ? ProcessOperationUserMessages.HighPriorityWarning
                : null;

        public static bool IsBlocked(ProcessPriorityClass priority) =>
            priority == ProcessPriorityClass.RealTime;

        public static void ThrowIfBlocked(ProcessPriorityClass priority)
        {
            if (IsBlocked(priority))
            {
                throw new InvalidOperationException(ProcessOperationUserMessages.RealtimePriorityBlocked);
            }
        }
    }
}
