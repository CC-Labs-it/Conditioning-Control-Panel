using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// What Windows reads off a downloaded installer, for <see cref="InstallerTrust"/>: WinVerifyTrust on the
    /// file, the certificate of the signature it accepted, and the version details. The rules that judge
    /// these readings are in InstallerTrust; nothing here decides.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal sealed class WindowsAuthenticode : InstallerTrust.IInspector
    {
        public (int Result, X500DistinguishedName? Subject) Verify(string path) => Pass(path, revocation: false);

        public (string? Name, string? Version) ProductOf(string path)
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return (info.ProductName, info.ProductVersion);
        }

        /// <summary>A second pass with the revocation lookup on. Only the two plain "revoked" answers count.</summary>
        public bool IsRevoked(string path) => Pass(path, revocation: true).Result is CERT_E_REVOKED or CRYPT_E_REVOKED;

        private const uint WTD_UI_NONE = 2;
        private const uint WTD_REVOKE_NONE = 0;
        private const uint WTD_REVOKE_WHOLECHAIN = 1;
        private const uint WTD_CHOICE_FILE = 1;
        private const uint WTD_STATEACTION_VERIFY = 1;
        private const uint WTD_STATEACTION_CLOSE = 2;
        private const uint WTD_REVOCATION_CHECK_NONE = 0x10;
        private const uint WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x80;
        private const int CERT_E_REVOKED = unchecked((int)0x800B010C);
        private const int CRYPT_E_REVOKED = unchecked((int)0x80092010);
        private static readonly IntPtr NoWindow = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, int fCounterSigner, uint idxCounterSigner);

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);

        /// <summary>One WinVerifyTrust pass over the file: its result, and on success the subject of the
        /// certificate behind the signature Windows accepted.</summary>
        private static (int Result, X500DistinguishedName? Subject) Pass(string path, bool revocation)
        {
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
            var pPath = Marshal.StringToHGlobalUni(path);
            var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = revocation ? WTD_REVOKE_WHOLECHAIN : WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = pFile,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = revocation ? WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT : WTD_REVOCATION_CHECK_NONE,
            };
            try
            {
                Marshal.StructureToPtr(new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                    pcwszFilePath = pPath,
                }, pFile, false);

                var hr = WinVerifyTrust(NoWindow, ref action, ref data);
                if (hr != 0) return (hr, null);

                // The certificate of the signature Windows just accepted, read from its own state: a
                // second read of the file could see another one.
                var prov = WTHelperProvDataFromStateData(data.hWVTStateData);
                var signerInfo = prov == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(prov, 0, 0, 0);
                var provCert = signerInfo == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signerInfo, 0);
                // CRYPT_PROVIDER_CERT { DWORD cbStruct; PCCERT_CONTEXT pCert; ... }: the pointer sits one
                // pointer-width in, on 32 and 64 bit alike.
                var context = provCert == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(provCert, IntPtr.Size);
                if (context == IntPtr.Zero) return (0, null);

                using var cert = new X509Certificate2(context);   // its own copy of the context
                return (0, new X500DistinguishedName(cert.SubjectName.RawData));
            }
            finally
            {
                data.dwStateAction = WTD_STATEACTION_CLOSE;
                WinVerifyTrust(NoWindow, ref action, ref data);
                Marshal.FreeHGlobal(pFile);
                Marshal.FreeHGlobal(pPath);
            }
        }
    }
}
