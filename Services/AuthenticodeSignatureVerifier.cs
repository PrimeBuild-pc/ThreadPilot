/*
 * ThreadPilot - Windows Authenticode verification for update installers.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;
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
                var trustStatus = VerifyAuthenticodeImage(installerPath);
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

        private static int VerifyAuthenticodeImage(string installerPath)
        {
            var filePath = Marshal.StringToHGlobalUni(Path.GetFullPath(installerPath));
            nint fileInfo = nint.Zero;
            nint trustDataPointer = nint.Zero;
            var trustData = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = UiChoiceNone,
                RevocationChecks = RevokeWholeChain,
                UnionChoice = ChoiceFile,
                StateAction = StateActionVerify,
                ProviderFlags = RevocationCheckChainExcludeRoot,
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
