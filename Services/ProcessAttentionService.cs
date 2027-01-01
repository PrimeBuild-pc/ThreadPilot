/*
 * ThreadPilot - local, read-only facts about a running program for the "processes to check" marker.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography;

    /// <summary>What the marker shows for one program. Sha256 is filled only when there is a reason.</summary>
    public sealed record ProcessAttentionAssessment(ProcessAttentionReasons Reasons, string? Sha256)
    {
        public static ProcessAttentionAssessment Nothing { get; } = new(ProcessAttentionReasons.None, null);
    }

    public interface IProcessAttentionService
    {
        IReadOnlySet<int> GetProcessIdsWithPublicConnections();

        /// <summary>Reads the file: call it off the UI thread.</summary>
        ProcessAttentionAssessment Evaluate(string executablePath, bool hasPublicConnection);
    }

    public sealed class ProcessAttentionService : IProcessAttentionService
    {
        private const int AddressFamilyIpv4 = 2;
        private const int AddressFamilyIpv6 = 23;
        private const int TcpTableOwnerPidConnections = 4;
        private const int ErrorInsufficientBuffer = 122;
        private const int TcpEstablished = 5;

        private readonly ConcurrentDictionary<string, CachedFile> cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string, ProcessSignatureState> inspectSignature;

        public ProcessAttentionService()
            : this(WindowsAuthenticodeTrustProvider.InspectOffline)
        {
        }

        internal ProcessAttentionService(Func<string, ProcessSignatureState> inspectSignature) =>
            this.inspectSignature = inspectSignature;

        public ProcessAttentionAssessment Evaluate(string executablePath, bool hasPublicConnection)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return ProcessAttentionAssessment.Nothing;
            }

            try
            {
                var path = ProcessAttentionRules.NormalizePath(executablePath);
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    return ProcessAttentionAssessment.Nothing;
                }

                var stamp = (file.Length, file.LastWriteTimeUtc);
                if (!this.cache.TryGetValue(path, out var cached) || cached.Stamp != stamp)
                {
                    cached = new CachedFile(stamp, this.inspectSignature(path), null);
                    this.cache[path] = cached;
                }

                var reasons = ProcessAttentionRules.Evaluate(
                    path,
                    cached.Signature,
                    hasPublicConnection,
                    ProcessAttentionFolders.Current);
                if (reasons == ProcessAttentionReasons.None)
                {
                    return ProcessAttentionAssessment.Nothing;
                }

                if (cached.Sha256 == null)
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    cached = cached with { Sha256 = Convert.ToHexString(SHA256.HashData(stream)) };
                    this.cache[path] = cached;
                }

                return new ProcessAttentionAssessment(reasons, cached.Sha256);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // A file that cannot be read is unknown, not suspicious.
                return ProcessAttentionAssessment.Nothing;
            }
        }

        public IReadOnlySet<int> GetProcessIdsWithPublicConnections()
        {
            var processIds = new HashSet<int>();

            // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, PID.
            AddConnections(processIds, AddressFamilyIpv4, rowSize: 24, stateOffset: 0, remoteOffset: 12, addressLength: 4, pidOffset: 20);

            // MIB_TCP6ROW_OWNER_PID: local address, scope, port, remote address, scope, port, state, PID.
            AddConnections(processIds, AddressFamilyIpv6, rowSize: 56, stateOffset: 48, remoteOffset: 24, addressLength: 16, pidOffset: 52);
            return processIds;
        }

        private static void AddConnections(
            HashSet<int> processIds,
            int addressFamily,
            int rowSize,
            int stateOffset,
            int remoteOffset,
            int addressLength,
            int pidOffset)
        {
            var size = 0;
            _ = GetExtendedTcpTable(nint.Zero, ref size, false, addressFamily, TcpTableOwnerPidConnections, 0);

            // The table can grow between the two calls.
            for (var attempt = 0; attempt < 3 && size > 0; attempt++)
            {
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    var result = GetExtendedTcpTable(buffer, ref size, false, addressFamily, TcpTableOwnerPidConnections, 0);
                    if (result == ErrorInsufficientBuffer)
                    {
                        continue;
                    }

                    if (result != 0)
                    {
                        return;
                    }

                    var count = Marshal.ReadInt32(buffer);
                    var address = new byte[addressLength];
                    for (var i = 0; i < count; i++)
                    {
                        var row = buffer + sizeof(int) + (i * rowSize);
                        if (Marshal.ReadInt32(row, stateOffset) != TcpEstablished)
                        {
                            continue;
                        }

                        Marshal.Copy(row + remoteOffset, address, 0, addressLength);
                        if (ProcessAttentionRules.IsPublicAddress(new IPAddress(address)))
                        {
                            processIds.Add(Marshal.ReadInt32(row, pidOffset));
                        }
                    }

                    return;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern int GetExtendedTcpTable(
            nint table,
            ref int size,
            [MarshalAs(UnmanagedType.Bool)] bool order,
            int addressFamily,
            int tableClass,
            int reserved);

        private sealed record CachedFile((long Length, DateTime WriteTimeUtc) Stamp, ProcessSignatureState Signature, string? Sha256);
    }
}
