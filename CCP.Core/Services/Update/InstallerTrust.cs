using System;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The decision between downloading an installer and running it. The updater takes its Setup from the
    /// newest GitHub release, so whoever can publish a release there decides what runs on every member's
    /// PC. Three questions, in this order:
    ///
    ///  1. Does the platform accept the file's signature, and does the certificate it accepted belong to us?
    ///  2. Do the file's own version details, which sit inside the signed bytes, say it is this product
    ///     at exactly the version being offered? Without this an old genuine installer published under a
    ///     new tag would pass and put every member back on a build with known holes.
    ///  3. Has the signing certificate been revoked? Only a plain "revoked" answer counts; a certificate
    ///     authority that is slow or unreachable never stops an update.
    ///
    /// It fails closed: an unsigned file, a signature the platform refuses, another signer, another product
    /// or version, a platform with no check and an error inside the check all read as "not trusted".
    /// The rules live here; reading a file is the head's job (<see cref="IInspector"/>).
    /// </summary>
    public static class InstallerTrust
    {
        /// <summary>Who signed a file: the three subject fields of the signing certificate that say whose it is.</summary>
        public readonly record struct Signer(string CommonName, string Organization, string Country);

        /// <summary>
        /// The signers an installer may carry. Name, organisation and country, not the thumbprint: a renewed
        /// certificate keeps all three and changes its thumbprint. A renamed company adds its new entry
        /// here one release BEFORE it signs with the new name, or that release cannot update anyone.
        /// </summary>
        public static readonly Signer[] TrustedSigners =
        {
            new("CC Labs Srls", "CC Labs Srls", "IT"),
        };

        /// <summary>
        /// The product name the installer script stamps on the Setup (installer-avalonia.iss, MyAppName). A
        /// rename follows the signers' rule: the check accepts the new name one release BEFORE a Setup carries it.
        /// </summary>
        public const string ProductName = "Conditioning Control Panel";

        /// <summary>How long the revocation question may take before it counts as "no answer", which is not a veto.</summary>
        public static readonly TimeSpan RevocationWait = TimeSpan.FromSeconds(20);

        public enum Outcome
        {
            /// <summary>Signed by us, this product at the offered version, not revoked.</summary>
            Trusted,
            /// <summary>No signature, a broken one (a cut or altered file), or a chain the platform does not trust.</summary>
            NotSigned,
            /// <summary>A signature the platform accepts, from somebody else.</summary>
            WrongSigner,
            /// <summary>Signed by us, but another product or another version than the one offered.</summary>
            WrongProduct,
            /// <summary>Signed by us with a certificate its authority has since revoked.</summary>
            Revoked,
            /// <summary>No inspector for this platform: there is no check here, so nothing is trusted.</summary>
            Unsupported,
        }

        /// <param name="Signer">The signer the platform accepted, when there was one.</param>
        /// <param name="Detail">One technical line for the log.</param>
        public readonly record struct Verdict(Outcome Outcome, Signer? Signer, string Detail)
        {
            public bool Trusted => Outcome == Outcome.Trusted;
        }

        /// <summary>What a platform reads off a file. The Windows one is WindowsAuthenticode in the Avalonia head.</summary>
        public interface IInspector
        {
            /// <summary>
            /// Verifies the file's signature without asking about revocation. Result is 0 when the platform
            /// accepts it; Subject is then the subject of the certificate that made the accepted signature.
            /// </summary>
            (int Result, X500DistinguishedName? Subject) Verify(string path);

            /// <summary>The product name and product version in the file's version details.</summary>
            (string? Name, string? Version) ProductOf(string path);

            /// <summary>Asks the certificate authority. True only for a plain "revoked"; offline or unsure is false.</summary>
            bool IsRevoked(string path);
        }

        /// <summary>Exact match on all three fields; an empty field never matches.</summary>
        public static bool IsTrusted(Signer signer) =>
            !string.IsNullOrEmpty(signer.CommonName) && !string.IsNullOrEmpty(signer.Organization) &&
            !string.IsNullOrEmpty(signer.Country) && TrustedSigners.Contains(signer);

        /// <summary>The signer fields of a certificate subject (the first CN, O and C it carries).</summary>
        public static Signer SignerOf(X500DistinguishedName subject)
        {
            string cn = "", org = "", country = "";
            foreach (var rdn in subject.EnumerateRelativeDistinguishedNames())
            {
                if (rdn.HasMultipleElements) continue;
                var value = rdn.GetSingleElementValue() ?? "";
                switch (rdn.GetSingleElementType().Value)
                {
                    case "2.5.4.3": if (cn.Length == 0) cn = value; break;
                    case "2.5.4.10": if (org.Length == 0) org = value; break;
                    case "2.5.4.6": if (country.Length == 0) country = value; break;
                }
            }
            return new Signer(cn, org, country);
        }

        /// <summary>
        /// Whether a file's version details name this product at exactly <paramref name="offeredVersion"/>.
        /// Inno Setup pads both fields with spaces, so they are trimmed; nothing else is forgiven.
        /// </summary>
        public static bool IsThisRelease(string? productName, string? productVersion, string? offeredVersion) =>
            !string.IsNullOrWhiteSpace(offeredVersion)
            && string.Equals(productName?.Trim(), ProductName, StringComparison.Ordinal)
            && string.Equals(productVersion?.Trim(), offeredVersion.Trim(), StringComparison.Ordinal);

        /// <summary>
        /// Questions 1 and 2 on readings already taken: the signature result (0 = accepted), the subject of
        /// the certificate that made it, and the file's product name and version. Revocation is not asked here.
        /// </summary>
        public static Verdict Judge(int signatureResult, X500DistinguishedName? subject,
            string? productName, string? productVersion, string? offeredVersion)
        {
            if (signatureResult != 0)
                return new Verdict(Outcome.NotSigned, null, $"the signature is not accepted (0x{signatureResult:X8})");
            if (subject == null)
                return new Verdict(Outcome.NotSigned, null, "the file was accepted but no signer was named");
            var who = SignerOf(subject);
            if (!IsTrusted(who))
                return new Verdict(Outcome.WrongSigner, who, $"signed by somebody else: {subject.Name}");
            if (!IsThisRelease(productName, productVersion, offeredVersion))
                return new Verdict(Outcome.WrongProduct, who,
                    $"signed by us, but it is \"{productName?.Trim()}\" {productVersion?.Trim()}, not \"{ProductName}\" {offeredVersion}");
            return new Verdict(Outcome.Trusted, who, $"signed by {subject.Name}, {ProductName} {offeredVersion?.Trim()}");
        }

        /// <summary>
        /// Whether the file at <paramref name="path"/> may be run as our installer for
        /// <paramref name="offeredVersion"/>. The inspector reads the whole file and may ask the certificate
        /// authority, so call this off the UI thread. Never throws. No inspector means nothing is trusted.
        /// </summary>
        public static Verdict Check(string path, string offeredVersion, IInspector? inspector, TimeSpan? revocationWait = null)
        {
            if (inspector == null)
                return new Verdict(Outcome.Unsupported, null, "there is no signature check on this platform");
            try
            {
                var (result, subject) = inspector.Verify(path);
                var (name, version) = result == 0 ? inspector.ProductOf(path) : default;
                var verdict = Judge(result, subject, name, version, offeredVersion);
                if (verdict.Trusted && IsRevoked(inspector, path, revocationWait ?? RevocationWait))
                    return new Verdict(Outcome.Revoked, verdict.Signer, "the signing certificate has been revoked");
                return verdict;
            }
            catch (Exception ex)
            {
                return new Verdict(Outcome.NotSigned, null, $"the signature check failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        /// <summary>
        /// Revocation as a veto only. The question may hash the file again and wait on a server, so it gets
        /// <paramref name="wait"/>; no answer in that time, like an error while asking, reads as not revoked.
        /// </summary>
        private static bool IsRevoked(IInspector inspector, string path, TimeSpan wait)
        {
            try
            {
                var asked = Task.Run(() => inspector.IsRevoked(path));
                _ = asked.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // a late fault is observed
                return asked.Wait(wait) && asked.Result;
            }
            catch { return false; }
        }
    }

    /// <summary>A downloaded installer did not pass <see cref="InstallerTrust.Check"/> and was not run.</summary>
    public sealed class InstallerNotTrustedException : Exception
    {
        public InstallerTrust.Verdict Verdict { get; }

        public InstallerNotTrustedException(InstallerTrust.Verdict verdict)
            : base($"The downloaded installer was not run ({verdict.Outcome}): {verdict.Detail}")
            => Verdict = verdict;
    }
}
