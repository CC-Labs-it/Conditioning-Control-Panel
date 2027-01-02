using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CCP.Core.Vr
{
    /// <summary>
    /// The bridge's self-signed certificate, made once per install and kept in DataDir as a PKCS#12 file. Its subject
    /// alternative names are the PC's private IPv4 addresses (plus loopback); a new one is made only when the address
    /// the bridge listens on is not among them or the old one is near its end, because every new certificate means
    /// each headset accepts it again.
    /// </summary>
    internal static class VrBridgeCert
    {
        public const string FileName = "vr-bridge-cert.pfx";
        public const int ValidDays = 825;
        private const string Subject = "CN=Local Media Bridge";

        public static X509Certificate2 LoadOrCreate(string dataDir, IPAddress bindAddress, IReadOnlyList<IPAddress> lanAddresses)
        {
            Directory.CreateDirectory(dataDir);
            var path = Path.Combine(dataDir, FileName);
            if (File.Exists(path))
            {
                X509Certificate2? old = null;
                try
                {
                    old = Load(File.ReadAllBytes(path));
                    if (old.HasPrivateKey && old.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(30)
                        && Covers(old, bindAddress))
                        return old;
                }
                catch { /* unreadable: made again below */ }
                old?.Dispose();
            }

            var names = new List<IPAddress> { bindAddress, IPAddress.Loopback };
            foreach (var a in lanAddresses) if (!names.Contains(a)) names.Add(a);
            var pfx = Create(names);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, pfx);
            File.Move(tmp, path, overwrite: true);
            return Load(pfx);
        }

        /// <summary>True when the certificate names <paramref name="address"/> in its subject alternative names.</summary>
        public static bool Covers(X509Certificate2 cert, IPAddress address)
        {
            foreach (var ext in cert.Extensions)
            {
                if (ext is X509SubjectAlternativeNameExtension san)
                    foreach (var ip in san.EnumerateIPAddresses())
                        if (ip.Equals(address)) return true;
            }
            return false;
        }

        internal static byte[] Create(IReadOnlyList<IPAddress> addresses)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var req = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256);
            var san = new SubjectAlternativeNameBuilder();
            foreach (var a in addresses) san.AddIpAddress(a);
            req.CertificateExtensions.Add(san.Build());
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));          // server authentication
            req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
            var now = DateTimeOffset.UtcNow;
            using var cert = req.CreateSelfSigned(now.AddDays(-1), now.AddDays(ValidDays));
            return cert.Export(X509ContentType.Pkcs12);
        }

        /// <summary>Windows SChannel needs a user key. On macOS .NET imports into a temporary keychain
        /// and cleans it up on disposal. The remaining platforms support ephemeral import.</summary>
        internal static X509Certificate2 Load(byte[] pfx)
        {
            var flags = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet
                : OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet
                : X509KeyStorageFlags.EphemeralKeySet;
#if NET9_0_OR_GREATER
            return X509CertificateLoader.LoadPkcs12(pfx, null, flags);
#else
            return new X509Certificate2(pfx, (string?)null, flags);
#endif
        }
    }
}
