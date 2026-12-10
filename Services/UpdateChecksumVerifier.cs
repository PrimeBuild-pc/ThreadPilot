/*
 * ThreadPilot - SHA256SUMS parsing and verification.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;

    public static class UpdateChecksumVerifier
    {
        public static bool TryFindExpectedHash(string checksumsText, string fileName, out string expectedHash)
        {
            expectedHash = string.Empty;
            if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(fileName))
            {
                return false;
            }

            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matchingEntries = 0;
            foreach (var rawLine in checksumsText.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (line.Length > 0 && line[0] == '\uFEFF')
                {
                    line = line[1..];
                }

                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                if (!TryParseEntry(line, out var listedName, out var hash) ||
                    !seenNames.Add(listedName))
                {
                    expectedHash = string.Empty;
                    return false;
                }

                if (string.Equals(listedName, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    expectedHash = hash;
                    matchingEntries++;
                }
            }

            if (matchingEntries != 1)
            {
                expectedHash = string.Empty;
                return false;
            }

            return true;
        }

        private static bool TryParseEntry(string line, out string fileName, out string hash)
        {
            fileName = string.Empty;
            hash = string.Empty;

            if (line.StartsWith("SHA256(", StringComparison.OrdinalIgnoreCase))
            {
                var close = line.IndexOf(')', 7);
                if (close <= 7 || close + 1 >= line.Length || line[close + 1] != '=')
                {
                    return false;
                }

                fileName = line[7..close];
                hash = line[(close + 2)..];
            }
            else
            {
                if (line.Length < 66 || !IsHash(line[..64]) || !char.IsWhiteSpace(line[64]))
                {
                    return false;
                }

                var remainder = line[64..].TrimStart(' ', '\t');
                if (remainder.StartsWith('*'))
                {
                    remainder = remainder[1..];
                }

                fileName = remainder.TrimEnd(' ', '\t');
                hash = line[..64];
            }

            if (!IsHash(hash) ||
                string.IsNullOrWhiteSpace(fileName) ||
                fileName.Contains('/') ||
                fileName.Contains('\\') ||
                !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
            {
                return false;
            }

            hash = hash.ToUpperInvariant();
            return true;
        }

        public static string ComputeSha256(string filePath)
        {
            using var stream = File.OpenRead(filePath);
            var hash = SHA256.HashData(stream);
            return string.Concat(hash.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
        }

        public static bool Verify(string filePath, string expectedHash)
        {
            return string.Equals(ComputeSha256(filePath), expectedHash, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsHash(string value)
        {
            return value.Length == 64 && value.All(Uri.IsHexDigit);
        }
    }
}
