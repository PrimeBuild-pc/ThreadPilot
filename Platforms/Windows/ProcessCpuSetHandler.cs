namespace ThreadPilot.Platforms.Windows
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.Runtime.InteropServices;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32.SafeHandles;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public class ProcessCpuSetHandler : IProcessCpuSetHandler
    {
        private static CpuSetMapping staticCpuSetMapping = CpuSetMapping.Empty;
        private static readonly object staticInitLock = new object();
        private static bool staticInitialized = false;
        private static long lastCpuSetMappingFailureTicks = -1;

        private static readonly TimeSpan CpuSetMappingRetryInterval = TimeSpan.FromSeconds(30);

        private readonly Queue<CpuTimeTimestamp> cpuTimeMovingAverageBuffer = new();
        private readonly string executableName;
        private readonly uint pid;
        private readonly IProcessCpuSetNativeApi nativeApi;
        private readonly CpuSetMapping cpuSetMapping;
        private readonly ILogger? logger;

        private SafeProcessHandle? queryLimitedInfoHandle;
        private SafeProcessHandle? setLimitedInfoHandle;
        private readonly int queryOpenError;
        private bool disposed = false;

        public ProcessCpuSetHandler(uint processId, string executableName, ILogger? logger = null)
            : this(processId, executableName, ProcessCpuSetNativeApi.Instance, EnsureStaticInitialization(ProcessCpuSetNativeApi.Instance), logger)
        {
        }

        internal ProcessCpuSetHandler(
            uint processId,
            string executableName,
            IProcessCpuSetNativeApi nativeApi,
            CpuSetMapping cpuSetMapping,
            ILogger? logger = null)
        {
            this.pid = processId;
            this.executableName = executableName ?? $"PID_{processId}";
            this.nativeApi = nativeApi ?? throw new ArgumentNullException(nameof(nativeApi));
            this.cpuSetMapping = cpuSetMapping ?? throw new ArgumentNullException(nameof(cpuSetMapping));
            this.logger = logger;

            // Open handle for querying process information
            this.queryLimitedInfoHandle = this.nativeApi.OpenProcess(
                ProcessAccessFlags.PROCESS_QUERY_LIMITED_INFORMATION,
                false,
                processId);
            this.queryOpenError = 0;

            if (this.queryLimitedInfoHandle == null || this.queryLimitedInfoHandle.IsInvalid)
            {
                this.queryOpenError = this.nativeApi.GetLastWin32Error();
                this.logger?.LogWarning("Failed to open process {ProcessId} for querying: {Error}", processId, new Win32Exception(this.queryOpenError).Message);
            }
        }

        public uint ProcessId => this.pid;

        public string ExecutableName => this.executableName;

        public bool IsValid => this.queryLimitedInfoHandle != null && !this.queryLimitedInfoHandle.IsInvalid;

        internal CpuSetMapping Mapping => this.cpuSetMapping;

        internal CpuSetIdRead ReadDefaultCpuSets()
        {
            if (!this.IsValid)
            {
                return new CpuSetIdRead(
                    this.queryOpenError == 5 ? CpuSetReadKind.AccessDenied : CpuSetReadKind.Unavailable,
                    [],
                    this.queryOpenError);
            }

            var ids = this.TryGetDefaultCpuSetIds();
            if (ids == null)
            {
                return new CpuSetIdRead(CpuSetReadKind.Unavailable, [], this.nativeApi.GetLastWin32Error());
            }

            return new CpuSetIdRead(ids.Count == 0 ? CpuSetReadKind.Empty : CpuSetReadKind.Read, ids, 0);
        }

        public IReadOnlyList<int>? GetDefaultCpuSetLogicalProcessorIndexes()
        {
            var cpuSetIds = this.TryGetDefaultCpuSetIds();
            if (cpuSetIds == null)
            {
                return null;
            }

            var indexes = new List<int>(cpuSetIds.Count);
            foreach (var cpuSetId in cpuSetIds)
            {
                if (!this.cpuSetMapping.TryGetProcessorRef(cpuSetId, out var processor))
                {
                    return null;
                }

                indexes.Add(processor.GlobalIndex);
            }

            return indexes.Distinct().OrderBy(index => index).ToList();
        }

        private static CpuSetMapping EnsureStaticInitialization(IProcessCpuSetNativeApi nativeApi)
        {
            if (staticInitialized)
            {
                return staticCpuSetMapping;
            }

            lock (staticInitLock)
            {
                if (staticInitialized)
                {
                    return staticCpuSetMapping;
                }

                if (lastCpuSetMappingFailureTicks >= 0 &&
                    Environment.TickCount64 - lastCpuSetMappingFailureTicks < CpuSetMappingRetryInterval.TotalMilliseconds)
                {
                    return CpuSetMapping.Empty;
                }

                try
                {
                    staticCpuSetMapping = GetCpuSetMapping(nativeApi);
                    lastCpuSetMappingFailureTicks = -1;

                    staticInitialized = true;
                    return staticCpuSetMapping;
                }
                catch (Exception)
                {
                    staticCpuSetMapping = CpuSetMapping.Empty;
                    lastCpuSetMappingFailureTicks = Environment.TickCount64;
                    return CpuSetMapping.Empty;
                }
            }
        }

        public double GetAverageCpuUsage()
        {
            if (this.queryLimitedInfoHandle == null || this.queryLimitedInfoHandle.IsInvalid)
            {
                return -1;
            }

            try
            {
                DateTime now = DateTime.Now;

                // Remove datapoints older than 30 seconds from the moving average buffer
                while (this.cpuTimeMovingAverageBuffer.Count > 0)
                {
                    TimeSpan datapointAge = now - this.cpuTimeMovingAverageBuffer.Peek().Timestamp;
                    if (datapointAge.TotalSeconds > 30)
                    {
                        this.cpuTimeMovingAverageBuffer.Dequeue();
                    }
                    else
                    {
                        break;
                    }
                }

                // Get the current total CPU time of the process
                bool success = this.nativeApi.GetProcessTimes(
                    this.queryLimitedInfoHandle,
                    out _,
                    out _,
                    out FILETIME kernelTime,
                    out FILETIME userTime);

                if (!success)
                {
                    return -1;
                }

                TimeSpan totalCpuTime = TimeSpan.FromTicks((long)(kernelTime.ULong + userTime.ULong));
                this.cpuTimeMovingAverageBuffer.Enqueue(new CpuTimeTimestamp
                {
                    Timestamp = now,
                    TotalCpuTime = totalCpuTime,
                });

                // Need at least 2 samples to calculate usage
                if (this.cpuTimeMovingAverageBuffer.Count < 2)
                {
                    return 0;
                }

                // Take the CPU time from now and (up to) a minute ago, and get the average usage %
                CpuTimeTimestamp startDatapoint = this.cpuTimeMovingAverageBuffer.Peek();
                TimeSpan deltaTime = now - startDatapoint.Timestamp;
                TimeSpan deltaCpuTime = totalCpuTime - startDatapoint.TotalCpuTime;

                if (deltaCpuTime.Ticks == 0 || deltaTime.Ticks == 0)
                {
                    return 0;
                }

                return (double)deltaCpuTime.Ticks / deltaTime.Ticks / Environment.ProcessorCount;
            }
            catch
            {
                return -1;
            }
        }

        public bool ApplyCpuSetMask(long affinityMask, bool clearMask = false) =>
            this.ApplyCpuSetMaskDetailed(affinityMask, clearMask).Success;

        public CpuSetApplyResult ApplyCpuSetMaskDetailed(long affinityMask, bool clearMask = false)
        {
            if (this.disposed)
            {
                throw new ObjectDisposedException(nameof(ProcessCpuSetHandler));
            }

            // Legacy mask support is intentionally limited to single-group systems where
            // logical processors 0-63 map to processor group 0. CpuSelection will replace
            // this path for group-aware selections in a later phase.
            if (this.cpuSetMapping.IsEmpty)
            {
                this.logger?.LogWarning("CPU Set mapping not available. Cannot apply CPU Sets to process {ProcessId}", this.pid);
                return CpuSetApplyResult.Failed(
                    AffinityApplyErrorCodes.CpuSetsUnavailable,
                    ProcessOperationUserMessages.CpuSetsUnavailable,
                    $"CPU Set mapping is not available for process '{this.executableName}' (PID: {this.pid}).");
            }

            var handleResult = this.EnsureSetHandleDetailed();
            if (!handleResult.Success)
            {
                return handleResult;
            }

            if (clearMask)
            {
                return this.ApplyCpuSetIdsDetailed(null, 0, "clear CPU Set");
            }

            var cpuSetIds = this.cpuSetMapping.ResolveLegacyAffinityMask(affinityMask, Environment.ProcessorCount);

            if (cpuSetIds.Count == 0)
            {
                this.logger?.LogWarning(
                    "No valid CPU Set IDs found for affinity mask 0x{AffinityMask:X} on process '{ExecutableName}'",
                    affinityMask, this.executableName);
                return CpuSetApplyResult.Failed(
                    AffinityApplyErrorCodes.InvalidTopology,
                    ProcessOperationUserMessages.InvalidTopology,
                    $"No valid CPU Set IDs found for affinity mask 0x{affinityMask:X} on process '{this.executableName}'.");
            }

            var cpuSetIdsArray = cpuSetIds.ToArray();
            var result = this.ApplyCpuSetIdsDetailed(cpuSetIdsArray, (uint)cpuSetIdsArray.Length, "apply CPU Set");

            if (result.Success)
            {
                this.logger?.LogInformation(
                    "Applied CPU Set (affinity mask 0x{AffinityMask:X}) to '{ExecutableName}' (PID: {ProcessId})",
                    affinityMask, this.executableName, this.pid);
            }

            return result;
        }

        public bool ApplyCpuSelection(CpuSelection? selection, bool clearSelection = false) =>
            this.ApplyCpuSelectionDetailed(selection, clearSelection).Success;

        public CpuSetApplyResult ApplyCpuSelectionDetailed(CpuSelection? selection, bool clearSelection = false)
        {
            if (this.disposed)
            {
                throw new ObjectDisposedException(nameof(ProcessCpuSetHandler));
            }

            var handleResult = this.EnsureSetHandleDetailed();
            if (!handleResult.Success)
            {
                return handleResult;
            }

            if (clearSelection)
            {
                return this.ApplyCpuSetIdsDetailed(null, 0, "clear CPU Set selection");
            }

            ArgumentNullException.ThrowIfNull(selection);

            var cpuSetIds = this.cpuSetMapping.ResolveCpuSetIds(selection);
            if (cpuSetIds.Count == 0)
            {
                this.logger?.LogWarning(
                    "No valid CPU Set IDs resolved for CPU selection on process '{ExecutableName}' (PID: {ProcessId})",
                    this.executableName,
                    this.pid);
                return CpuSetApplyResult.Failed(
                    AffinityApplyErrorCodes.InvalidTopology,
                    ProcessOperationUserMessages.InvalidTopology,
                    $"No valid CPU Set IDs resolved for CPU selection on process '{this.executableName}' (PID: {this.pid}).");
            }

            var unavailableCpuSetIds = this.GetUnavailableAllocatedCpuSetIds(cpuSetIds);
            if (unavailableCpuSetIds.Count > 0)
            {
                return CpuSetApplyResult.Failed(
                    AffinityApplyErrorCodes.CpuSetsUnavailable,
                    ProcessOperationUserMessages.CpuSetsUnavailable,
                    $"CPU Set IDs allocated to another process cannot be used: {string.Join(", ", unavailableCpuSetIds)}.");
            }

            var cpuSetIdsArray = cpuSetIds.ToArray();
            return this.ApplyCpuSetIdsDetailed(cpuSetIdsArray, (uint)cpuSetIdsArray.Length, "apply CPU Set selection");
        }

        private bool EnsureSetHandle()
        {
            return this.EnsureSetHandleDetailed().Success;
        }

        private CpuSetApplyResult EnsureSetHandleDetailed()
        {
            if (this.setLimitedInfoHandle == null)
            {
                this.setLimitedInfoHandle = this.nativeApi.OpenProcess(
                    ProcessAccessFlags.PROCESS_SET_LIMITED_INFORMATION,
                    false,
                    this.pid);

                if (this.setLimitedInfoHandle == null || this.setLimitedInfoHandle.IsInvalid)
                {
                    int openError = this.nativeApi.GetLastWin32Error();
                    string extraHelpString = (openError == 5)
                        ? $" {ProcessOperationUserMessages.AdminClarification}"
                        : string.Empty;
                    this.logger?.LogWarning(
                        "Could not open process '{ExecutableName}' (PID: {ProcessId}) for setting affinity: {Error}{Help}",
                        this.executableName, this.pid, new Win32Exception(openError).Message, extraHelpString);
                    return this.CreateNativeFailureResult(
                        "open process for CPU Set changes",
                        openError);
                }
            }
            else if (this.setLimitedInfoHandle.IsInvalid)
            {
                // The handle was already made previously and failed, don't bother trying again
                return CpuSetApplyResult.Failed(
                    AffinityApplyErrorCodes.CpuSetsUnavailable,
                    ProcessOperationUserMessages.CpuSetsUnavailable,
                    $"The cached CPU Set handle for '{this.executableName}' (PID: {this.pid}) is invalid.");
            }

            return CpuSetApplyResult.Succeeded($"CPU Set handle is available for '{this.executableName}' (PID: {this.pid}).");
        }

        private bool ApplyCpuSetIds(uint[]? cpuSetIds, uint cpuSetIdCount, string operationName)
        {
            return this.ApplyCpuSetIdsDetailed(cpuSetIds, cpuSetIdCount, operationName).Success;
        }

        private CpuSetApplyResult ApplyCpuSetIdsDetailed(uint[]? cpuSetIds, uint cpuSetIdCount, string operationName)
        {
            bool success = this.nativeApi.SetProcessDefaultCpuSets(this.setLimitedInfoHandle!, cpuSetIds, cpuSetIdCount);
            if (success)
            {
                if (!this.VerifyCpuSetIds(cpuSetIds ?? [], cpuSetIdCount))
                {
                    return CpuSetApplyResult.Failed(
                        AffinityApplyErrorCodes.NativeApplyFailed,
                        ProcessOperationUserMessages.CpuSetsUnavailable,
                        $"Windows did not verify the requested CPU Sets for '{this.executableName}' (PID: {this.pid}).");
                }

                this.logger?.LogInformation(
                    "Completed {OperationName} for '{ExecutableName}' (PID: {ProcessId})",
                    operationName,
                    this.executableName,
                    this.pid);
                return CpuSetApplyResult.Succeeded(
                    $"Completed {operationName} for '{this.executableName}' (PID: {this.pid}).");
            }

            int error = this.nativeApi.GetLastWin32Error();
            string errorMessage = $"Could not {operationName} for '{this.executableName}' (PID: {this.pid}): {new Win32Exception(error).Message}";
            if (error == 5)
            {
                errorMessage += $" {ProcessOperationUserMessages.AdminClarification}";
            }

            this.logger?.LogWarning("{Message}", errorMessage);
            return this.CreateNativeFailureResult(operationName, error, errorMessage, handleOpened: true);
        }

        private bool VerifyCpuSetIds(uint[] expected, uint expectedCount)
        {
            var observed = this.TryGetDefaultCpuSetIds();
            return observed != null &&
                observed.OrderBy(id => id).SequenceEqual(expected.Take((int)expectedCount).OrderBy(id => id));
        }

        private List<uint>? TryGetDefaultCpuSetIds()
        {
            if (!this.IsValid)
            {
                return null;
            }

            var firstCallSucceeded = this.nativeApi.GetProcessDefaultCpuSets(
                this.queryLimitedInfoHandle!, null, 0, out var requiredCount);
            if (requiredCount == 0)
            {
                return firstCallSucceeded ? [] : null;
            }

            var observed = new uint[requiredCount];
            return this.nativeApi.GetProcessDefaultCpuSets(
                this.queryLimitedInfoHandle!, observed, requiredCount, out var observedCount)
                ? observed.Take((int)observedCount).ToList()
                : null;
        }

        private List<uint> GetUnavailableAllocatedCpuSetIds(IReadOnlyList<uint> selectedIds)
        {
            uint bufferLength = 0;
            if (!this.nativeApi.GetSystemCpuSetInformation(IntPtr.Zero, 0, ref bufferLength, this.queryLimitedInfoHandle!, 0) &&
                this.nativeApi.GetLastWin32Error() != 0x7A)
            {
                return [];
            }

            if (bufferLength == 0)
            {
                return [];
            }

            var selected = selectedIds.ToHashSet();
            var unavailable = new List<uint>();
            var buffer = Marshal.AllocHGlobal((int)bufferLength);
            try
            {
                if (!this.nativeApi.GetSystemCpuSetInformation(buffer, bufferLength, ref bufferLength, this.queryLimitedInfoHandle!, 0))
                {
                    return [];
                }

                for (var offset = 0; offset < bufferLength;)
                {
                    var item = Marshal.PtrToStructure<SYSTEM_CPU_SET_INFORMATION>(IntPtr.Add(buffer, offset));
                    if (item.Size == 0)
                    {
                        break;
                    }

                    const byte allocated = 1 << 1;
                    const byte allocatedToTarget = 1 << 2;
                    if (selected.Contains(item.Id) && (item.AllFlags & allocated) != 0 && (item.AllFlags & allocatedToTarget) == 0)
                    {
                        unavailable.Add(item.Id);
                    }

                    offset += (int)item.Size;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return unavailable;
        }

        // handleOpened: Windows granted the handle, then refused the call made with it. ThreadPilot always runs
        // elevated, so that is a kernel callback (anti-cheat, anti-tamper) stripping rights, not missing admin rights.
        private CpuSetApplyResult CreateNativeFailureResult(
            string operationName,
            int win32ErrorCode,
            string? technicalMessage = null,
            bool handleOpened = false)
        {
            var message = technicalMessage ??
                $"Could not {operationName} for '{this.executableName}' (PID: {this.pid}): {new Win32Exception(win32ErrorCode).Message}";
            var accessDenied = win32ErrorCode == 5;
            var protectedLikely = accessDenied && handleOpened;
            var userMessage = ProcessOperationUserMessages.CpuSetsUnavailable;
            if (accessDenied)
            {
                userMessage = protectedLikely ? ProcessOperationUserMessages.AntiCheatProtectedLikely : ProcessOperationUserMessages.AccessDenied;
            }

            return CpuSetApplyResult.Failed(
                accessDenied ? AffinityApplyErrorCodes.AccessDenied : AffinityApplyErrorCodes.NativeApplyFailed,
                userMessage,
                message,
                win32ErrorCode,
                isAccessDenied: accessDenied,
                isAntiCheatLikely: protectedLikely);
        }

        private static CpuSetMapping GetCpuSetMapping(IProcessCpuSetNativeApi nativeApi)
        {
            uint bufferLength = 0;

            // First call to get buffer size
            if (!nativeApi.GetSystemCpuSetInformation(IntPtr.Zero, 0, ref bufferLength, new SafeProcessHandle(), 0))
            {
                int error = nativeApi.GetLastWin32Error();
                if (error != 0x7A) // ERROR_INSUFFICIENT_BUFFER
                {
                    throw new Win32Exception(error, "Failed to query CPU Set information buffer size");
                }
            }

            Dictionary<ProcessorRef, uint> cpuSets = new Dictionary<ProcessorRef, uint>();
            IntPtr buffer = Marshal.AllocHGlobal((int)bufferLength);

            try
            {
                // Second call to get actual data
                if (!nativeApi.GetSystemCpuSetInformation(buffer, bufferLength, ref bufferLength, new SafeProcessHandle(), 0))
                {
                    throw new Win32Exception(nativeApi.GetLastWin32Error(), "Failed to get CPU Set information");
                }

                IntPtr current = buffer;
                IntPtr bufferEnd = buffer + (int)bufferLength;

                while (current.ToInt64() < bufferEnd.ToInt64())
                {
                    SYSTEM_CPU_SET_INFORMATION item = Marshal.PtrToStructure<SYSTEM_CPU_SET_INFORMATION>(current);

                    if (item.Type != CPU_SET_INFORMATION_TYPE.CpuSetInformation)
                    {
                        throw new InvalidCastException("Invalid CPU Set information type encountered");
                    }

                    var processor = CpuSetMapping.CreateProcessorRef(item.Group, item.LogicalProcessorIndex);
                    cpuSets[processor] = item.Id;

                    current = IntPtr.Add(current, (int)item.Size);
                }

                return CpuSetMapping.Create(cpuSets);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.queryLimitedInfoHandle?.Dispose();
            this.setLimitedInfoHandle?.Dispose();
            this.cpuTimeMovingAverageBuffer.Clear();

            this.disposed = true;
            GC.SuppressFinalize(this);
        }

        private class CpuTimeTimestamp
        {
            public DateTime Timestamp { get; init; }

            public TimeSpan TotalCpuTime { get; init; }
        }
    }
}
