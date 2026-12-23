namespace ThreadPilot.Core.Tests
{
    using System.ComponentModel;
    using ThreadPilot.Services;

    public sealed class LocalizedFailureClassificationTests
    {
        [Fact]
        public void TranslatedAccessDenied_IsStillReportedAsBlocked()
        {
            var ex = new InvalidOperationException("Accesso negato", new Win32Exception(5));

            Assert.Equal(
                ProcessOperationUserMessages.AccessDenied,
                ProcessMonitorManagerService.BuildAffinityOrPriorityBlockedMessage(ex));
        }

        [Fact]
        public void UnrelatedFailure_IsNotReportedAsBlocked()
        {
            var ex = new InvalidOperationException("Errore generico");

            Assert.Empty(ProcessMonitorManagerService.BuildAffinityOrPriorityBlockedMessage(ex));
        }
    }
}
