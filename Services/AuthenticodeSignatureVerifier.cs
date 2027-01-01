/*
 * ThreadPilot - Windows Authenticode verification for update installers.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;
    using Microsoft.Win32.SafeHandles;
    using System.Security.Cryptography;
    using System.Security.Cryptography.X509Certificates;

    public sealed record AuthenticodeTrustResult(UpdateSignatureStatus Status, string? PublisherSubject = null);

    public interface IAuthenticodeTrustProvider
    {
        AuthenticodeTrustResult VerifyImage(string installerPath);
    }

    public sealed class AuthenticodeSignatureVerifier : IUpdateSignatureVerifier
    {
        private readonly IAuthenticodeTrustProvider trustProvider;

        public AuthenticodeSignatureVerifier(IAuthenticodeTrustProvider trustProvider)
        {
            this.trustProvider = trustProvider ?? throw new ArgumentNullException(nameof(trustProvider));
        }

        public UpdateSignatureStatus Verify(string installerPath, string? expectedPublisher)
        {
            var result = this.trustProvider.VerifyImage(installerPath);
            if (result.Status != UpdateSignatureStatus.Valid)
            {
                return result.Status;
            }

            if (expectedPublisher is null ||
                string.Equals(result.PublisherSubject, expectedPublisher, StringComparison.OrdinalIgnoreCase))
            {
                return UpdateSignatureStatus.Valid;
            }

            return UpdateSignatureStatus.Invalid;
        }
    }

    public sealed class WindowsAuthenticodeTrustProvider : IAuthenticodeTrustProvider
    {
        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private const uint UiChoiceNone = 2;
        private const uint RevokeWholeChain = 1;
        private const uint ChoiceFile = 1;
        private const uint StateActionVerify = 1;
        private const uint StateActionClose = 2;
        private const uint RevocationCheckChainExcludeRoot = 0x80;
        private const int TrustSuccess = 0;
        private const int TrustNoSignature = unchecked((int)0x800B0100);
        private const int CertERevocationFailure = unchecked((int)0x800B010E);
        private const int CryptERevocationOffline = unchecked((int)0x80092013);
        private const uint RevokeNone = 0;
        private const uint RevocationCheckNone = 0x10;
        private const uint CacheOnlyUrlRetrieval = 0x1000;
        private const int TrustBadDigest = unchecked((int)0x80096010);
        private const int TrustExplicitDistrust = unchecked((int)0x800B0111);
        private const int CertERevoked = unchecked((int)0x800B010C);
        private const int CryptERevoked = unchecked((int)0x80092010);

        public AuthenticodeTrustResult VerifyImage(string installerPath)
        {
            if (!File.Exists(installerPath))
            {
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Invalid);
            }

            if (!OperatingSystem.IsWindows())
            {
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Unknown);
            }

            try
            {
                var trustStatus = VerifyAuthenticodeImage(installerPath, RevokeWholeChain, RevocationCheckChainExcludeRoot);
                if (trustStatus == TrustNoSignature ||
                    trustStatus == CertERevocationFailure ||
                    trustStatus == CryptERevocationOffline)
                {
                    return new AuthenticodeTrustResult(UpdateSignatureStatus.Unknown);
                }

                if (trustStatus != TrustSuccess)
                {
                    return new AuthenticodeTrustResult(UpdateSignatureStatus.Invalid);
                }

                using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(installerPath));
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Valid, certificate.Subject);
            }
            catch (CryptographicException)
            {
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Invalid);
            }
            catch (PlatformNotSupportedException)
            {
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Unknown);
            }
            catch (DllNotFoundException)
            {
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Unknown);
            }
            catch (EntryPointNotFoundException)
            {
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Unknown);
            }
            catch (BadImageFormatException)
            {
                return new AuthenticodeTrustResult(UpdateSignatureStatus.Unknown);
            }
        }

        /// <summary>
        /// Judges the signature of a program without touching the network, counting Windows catalog signatures
        /// too: most system files have no signature of their own. Used only by the "processes to check" marker.
        /// </summary>
        public static ProcessSignatureState InspectOffline(string path)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var status = VerifyAuthenticodeImage(path, RevokeNone, RevocationCheckNone | CacheOnlyUrlRetrieval);
                return status switch
                {
                    TrustSuccess => ProcessSignatureState.Valid,
                    TrustBadDigest or TrustExplicitDistrust or CertERevoked or CryptERevoked => ProcessSignatureState.Invalid,
                    TrustNoSignature => InspectCatalogs(file.SafeFileHandle),
                    _ => ProcessSignatureState.Unknown,
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
            {
                return ProcessSignatureState.Unknown;
            }
        }

        // Only administrators can add a catalog, so a file whose hash one of them lists is signed and unchanged.
        private static ProcessSignatureState InspectCatalogs(SafeFileHandle file)
        {
            foreach (var algorithm in new[] { "SHA256", "SHA1" })
            {
                if (!CryptCATAdminAcquireContext2(out var admin, nint.Zero, algorithm, nint.Zero, 0))
                {
                    return ProcessSignatureState.Unknown;
                }

                try
                {
                    var hash = new byte[64];
                    var length = (uint)hash.Length;
                    if (!CryptCATAdminCalcHashFromFileHandle2(admin, file, ref length, hash, 0))
                    {
                        return ProcessSignatureState.Unknown;
                    }

                    var catalog = CryptCATAdminEnumCatalogFromHash(admin, hash, length, 0, nint.Zero);
                    if (catalog != nint.Zero)
                    {
                        _ = CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
                        return ProcessSignatureState.Valid;
                    }
                }
                finally
                {
                    _ = CryptCATAdminReleaseContext(admin, 0);
                }
            }

            return ProcessSignatureState.Unsigned;
        }

        private static int VerifyAuthenticodeImage(string installerPath, uint revocationChecks, uint providerFlags)
        {
            var filePath = Marshal.StringToHGlobalUni(Path.GetFullPath(installerPath));
            nint fileInfo = nint.Zero;
            nint trustDataPointer = nint.Zero;
            var trustData = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = UiChoiceNone,
                RevocationChecks = revocationChecks,
                UnionChoice = ChoiceFile,
                StateAction = StateActionVerify,
                ProviderFlags = providerFlags,
            };

            try
            {
                var trustFile = new WinTrustFileInfo
                {
                    StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                    FilePath = filePath,
                };
                fileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
                Marshal.StructureToPtr(trustFile, fileInfo, fDeleteOld: false);
                trustData.FileInfo = fileInfo;
                trustDataPointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustData>());
                Marshal.StructureToPtr(trustData, trustDataPointer, fDeleteOld: false);

                return WinVerifyTrust(nint.Zero, GenericVerifyV2, trustDataPointer);
            }
            finally
            {
                try
                {
                    if (trustDataPointer != nint.Zero)
                    {
                        trustData = Marshal.PtrToStructure<WinTrustData>(trustDataPointer);
                        trustData.StateAction = StateActionClose;
                        Marshal.StructureToPtr(trustData, trustDataPointer, fDeleteOld: false);
                        _ = WinVerifyTrust(nint.Zero, GenericVerifyV2, trustDataPointer);
                    }
                }
                finally
                {
                    if (trustDataPointer != nint.Zero)
                    {
                        Marshal.FreeHGlobal(trustDataPointer);
                    }

                    if (fileInfo != nint.Zero)
                    {
                        Marshal.FreeHGlobal(fileInfo);
                    }

                    Marshal.FreeHGlobal(filePath);
                }
            }
        }

        [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
        private static extern int WinVerifyTrust(
            nint windowHandle,
            [MarshalAs(UnmanagedType.LPStruct)] Guid actionId,
            nint trustData);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminAcquireContext2(
            out nint catAdmin,
            nint subsystem,
            string hashAlgorithm,
            nint strongHashPolicy,
            uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminCalcHashFromFileHandle2(
            nint catAdmin,
            SafeFileHandle file,
            ref uint hashLength,
            byte[] hash,
            uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = true)]
        private static extern nint CryptCATAdminEnumCatalogFromHash(
            nint catAdmin,
            byte[] hash,
            uint hashLength,
            uint flags,
            nint previousCatalog);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminReleaseCatalogContext(nint catAdmin, nint catalog, uint flags);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminReleaseContext(nint catAdmin, uint flags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFileInfo
        {
            public uint StructSize;

            public nint FilePath;

            public nint FileHandle;

            public nint KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustData
        {
            public uint StructSize;

            public nint PolicyCallbackData;

            public nint SipClientData;

            public uint UiChoice;

            public uint RevocationChecks;

            public uint UnionChoice;

            public nint FileInfo;

            public uint StateAction;

            public nint StateData;

            public nint UrlReference;

            public uint ProviderFlags;

            public uint UiContext;

            public nint SignatureSettings;
        }
    }
}
