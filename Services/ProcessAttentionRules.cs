/*
 * ThreadPilot - rules that decide which processes are worth checking. Not an antivirus.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using ThreadPilot.Models;

    public enum ProcessSignatureState
    {
        /// <summary>The signature could not be judged. Unknown is never suspicious.</summary>
        Unknown,
        Valid,
        Unsigned,

        /// <summary>A signature is present but the file no longer matches it, or it was revoked or distrusted.</summary>
        Invalid,
    }

    [Flags]
    public enum ProcessAttentionReasons
    {
        None = 0,
        SystemNameOutsideItsFolder = 1,
        InvalidSignature = 2,
        RunsFromRecycleBin = 4,
        DoubleExtension = 8,
        UnsignedInTemp = 16,
        UnsignedWithPublicConnection = 32,
    }

    public sealed record ProcessAttentionFolders(
        string Windows,
        IReadOnlyList<string> Temp,
        string ProgramData,
        string Public)
    {
        public static ProcessAttentionFolders Current { get; } = new(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            [
                Path.GetFullPath(Path.GetTempPath()),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SystemTemp"),
            ],
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetEnvironmentVariable("PUBLIC") ?? string.Empty);
    }

    public static class ProcessAttentionRules
    {
        private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "svchost.exe", "lsass.exe", "csrss.exe", "services.exe", "winlogon.exe", "smss.exe", "wininit.exe",
            "explorer.exe", "dwm.exe", "spoolsv.exe", "taskhostw.exe", "fontdrvhost.exe", "sihost.exe",
            "runtimebroker.exe", "conhost.exe", "ctfmon.exe", "dllhost.exe",
        };

        private static readonly HashSet<string> DecoyExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf", ".csv",
            ".jpg", ".jpeg", ".png", ".gif", ".mp3", ".mp4", ".zip", ".rar", ".7z", ".htm", ".html",
        };

        private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".scr", ".com", ".pif",
        };

        /// <summary>Turns the prefixes Windows reports for some system processes into a normal path.</summary>
        public static string NormalizePath(string path)
        {
            // conhost.exe, for one, is reported as \\?\C:\Windows\System32\conhost.exe.
            if (path.StartsWith(@"\??\", StringComparison.Ordinal)
                || (path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)))
            {
                return path[4..];
            }

            return path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path[12..])
                : path;
        }

        public static ProcessAttentionReasons Evaluate(
            string path,
            ProcessSignatureState signature,
            bool hasPublicConnection,
            ProcessAttentionFolders folders)
        {
            ArgumentNullException.ThrowIfNull(folders);
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            {
                return ProcessAttentionReasons.None;
            }

            var reasons = ProcessAttentionReasons.None;
            var fileName = Path.GetFileName(path);
            var directory = Path.GetDirectoryName(path) ?? string.Empty;

            if (SystemNames.Contains(fileName) && !IsExpectedSystemFolder(fileName, directory, folders.Windows))
            {
                reasons |= ProcessAttentionReasons.SystemNameOutsideItsFolder;
            }

            if (signature == ProcessSignatureState.Invalid)
            {
                reasons |= ProcessAttentionReasons.InvalidSignature;
            }

            if (path.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase))
            {
                reasons |= ProcessAttentionReasons.RunsFromRecycleBin;
            }

            if (ProgramExtensions.Contains(Path.GetExtension(fileName))
                && DecoyExtensions.Contains(Path.GetExtension(Path.GetFileNameWithoutExtension(fileName)).TrimEnd()))
            {
                reasons |= ProcessAttentionReasons.DoubleExtension;
            }

            if (signature != ProcessSignatureState.Unsigned)
            {
                return reasons;
            }

            if (folders.Temp.Any(temp => IsUnder(path, temp))
                || path.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase))
            {
                reasons |= ProcessAttentionReasons.UnsignedInTemp;
            }

            if (hasPublicConnection
                && (path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)
                    || path.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase)
                    || IsUnder(path, folders.Public)
                    || IsUnder(path, folders.ProgramData)))
            {
                reasons |= ProcessAttentionReasons.UnsignedWithPublicConnection;
            }

            return reasons;
        }

        public static ProcessAttentionLevel LevelOf(ProcessAttentionReasons reasons)
        {
            const ProcessAttentionReasons warnings = ProcessAttentionReasons.SystemNameOutsideItsFolder
                | ProcessAttentionReasons.InvalidSignature
                | ProcessAttentionReasons.RunsFromRecycleBin
                | ProcessAttentionReasons.DoubleExtension;

            if ((reasons & warnings) != 0)
            {
                return ProcessAttentionLevel.Warning;
            }

            return reasons == ProcessAttentionReasons.None ? ProcessAttentionLevel.None : ProcessAttentionLevel.Review;
        }

        /// <summary>Returns true for an address on the internet: not this PC, the local network or a multicast group.</summary>
        public static bool IsPublicAddress(IPAddress address)
        {
            ArgumentNullException.ThrowIfNull(address);
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (IPAddress.IsLoopback(address))
            {
                return false;
            }

            var bytes = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                // Only 2000::/3 is global unicast.
                return (bytes[0] & 0xE0) == 0x20;
            }

            return bytes[0] switch
            {
                0 or 10 or 127 => false,
                100 => bytes[1] is < 64 or > 127,
                169 => bytes[1] != 254,
                172 => bytes[1] is < 16 or > 31,
                192 => bytes[1] != 168,
                >= 224 => false,
                _ => true,
            };
        }

        private static bool IsExpectedSystemFolder(string fileName, string directory, string windows) =>
            IsSameFolder(directory, Path.Combine(windows, "System32"))
            || IsSameFolder(directory, Path.Combine(windows, "SysWOW64"))
            || (fileName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && IsSameFolder(directory, windows));

        private static bool IsSameFolder(string left, string right) =>
            string.Equals(
                Path.TrimEndingDirectorySeparator(left),
                Path.TrimEndingDirectorySeparator(right),
                StringComparison.OrdinalIgnoreCase);

        private static bool IsUnder(string path, string folder) =>
            !string.IsNullOrEmpty(folder)
            && path.StartsWith(
                Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }
}
