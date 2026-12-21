using System;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// <see cref="InstallerTrust"/>, the decision between an installer download and its run. The updater takes
/// its Setup from the newest GitHub release, so the only thing standing between "somebody published a
/// release" and "it ran on every member's PC" is who signed the file and which file of ours it is. The
/// names here are the ones on the certificate and in the version details of the shipped 7.5.0 Setup. The
/// Windows reading of a real file is tested with the head (WindowsAuthenticode, AppUpdaterTests).
/// </summary>
public sealed class InstallerTrustTests
{
    private const string Ours = "CN=CC Labs Srls, O=CC Labs Srls, L=Ercolano, C=IT";
    private static X500DistinguishedName Name(string subject) => new(subject);
    private static InstallerTrust.Signer Of(string subject) => InstallerTrust.SignerOf(Name(subject));

    /// <summary>A file as an inspector would read it; each test changes one reading.</summary>
    private sealed class Reading : InstallerTrust.IInspector
    {
        public int Result;
        public string? Subject = Ours;
        public string? Product = "Conditioning Control Panel".PadRight(60);   // Inno pads both fields
        public string? Version = "7.5.0".PadRight(50);
        public Func<bool> Revoked = () => false;
        public int ProductReads, RevocationAsks;

        public (int Result, X500DistinguishedName? Subject) Verify(string path) => (Result, Subject == null ? null : Name(Subject));
        public (string? Name, string? Version) ProductOf(string path) { ProductReads++; return (Product, Version); }
        public bool IsRevoked(string path) { RevocationAsks++; return Revoked(); }
    }

    private static InstallerTrust.Verdict Check(Reading reading, string offered = "7.5.0") =>
        InstallerTrust.Check("Setup.exe", offered, reading, TimeSpan.FromMilliseconds(300));

    [Fact]
    public void TheCertificateTheReleasesAreSignedWithIsTrusted()
    {
        Assert.Equal(new InstallerTrust.Signer("CC Labs Srls", "CC Labs Srls", "IT"), Of(Ours));
        Assert.True(InstallerTrust.IsTrusted(Of(Ours)));
    }

    [Theory]
    [InlineData("CN=CC Labs Srls, O=Somebody Else Ltd, C=IT")]                    // our name on another organisation
    [InlineData("CN=CC Labs Srls, O=CC Labs Srls, C=US")]                         // our name in another country
    [InlineData("CN=CC LABS SRLS, O=CC Labs Srls, C=IT")]                         // not the exact name
    [InlineData("CN=CC Labs Srls Holdings, O=CC Labs Srls, C=IT")]                // our name as a prefix
    [InlineData("O=CC Labs Srls, C=IT")]                                          // no common name
    [InlineData("CN=CC Labs Srls, C=IT")]                                         // no organisation
    [InlineData("CN=CC Labs Srls, O=CC Labs Srls")]                               // no country
    [InlineData("CN=Microsoft Corporation, O=Microsoft Corporation, C=US")]
    public void AnyOtherSubjectIsNot(string subject)
    {
        Assert.False(InstallerTrust.IsTrusted(Of(subject)));
        var verdict = Check(new Reading { Subject = subject });
        Assert.Equal(InstallerTrust.Outcome.WrongSigner, verdict.Outcome);
        Assert.False(verdict.Trusted);
    }

    // Every entry is complete: an entry with an empty field could never match, and a release signed under
    // it could update nobody.
    [Fact]
    public void EveryTrustedEntryNamesAllThreeFields()
    {
        Assert.False(InstallerTrust.IsTrusted(default));
        Assert.NotEmpty(InstallerTrust.TrustedSigners);
        Assert.All(InstallerTrust.TrustedSigners, s => Assert.True(InstallerTrust.IsTrusted(s)));
    }

    // The readings of the shipped 7.5.0 Setup, offered as 7.5.0: the one combination that may run.
    [Fact]
    public void OurSetupAtTheOfferedVersionIsTrusted()
    {
        var reading = new Reading();
        var verdict = Check(reading);
        Assert.Equal(InstallerTrust.Outcome.Trusted, verdict.Outcome);
        Assert.True(verdict.Trusted);
        Assert.Equal(InstallerTrust.TrustedSigners[0], verdict.Signer);
        Assert.Equal(1, reading.RevocationAsks);
    }

    // A genuine installer of ours under the wrong tag: an older build offered as a newer version (a forced
    // downgrade), another product signed with the same certificate, or a file with no details at all.
    [Theory]
    [InlineData("Conditioning Control Panel", "7.4.9", "99.0.0")]
    [InlineData("Conditioning Control Panel", "7.5.0", "7.5.1")]
    [InlineData("Conditioning Control Panel", "7.5.0.1221", "7.5.0")]
    [InlineData("Conditioning Control Panel", "7.5", "7.5.0")]
    [InlineData("Terms & Conditioning", "7.5.0", "7.5.0")]
    [InlineData("conditioning control panel", "7.5.0", "7.5.0")]
    [InlineData("Conditioning Control Panel Preview", "7.5.0", "7.5.0")]
    [InlineData("", "7.5.0", "7.5.0")]
    [InlineData(null, null, "7.5.0")]
    [InlineData("Conditioning Control Panel", "", "")]
    public void AnotherProductOrVersionIsNot(string? name, string? version, string offered)
    {
        Assert.False(InstallerTrust.IsThisRelease(name, version, offered));
        var reading = new Reading { Product = name, Version = version };
        Assert.Equal(InstallerTrust.Outcome.WrongProduct, Check(reading, offered).Outcome);
        Assert.Equal(0, reading.RevocationAsks);
    }

    [Fact]
    public void ASignatureThePlatformRefusesIsNotSigned()
    {
        var reading = new Reading { Result = unchecked((int)0x800B0100) };
        var verdict = Check(reading);
        Assert.Equal(InstallerTrust.Outcome.NotSigned, verdict.Outcome);
        Assert.Null(verdict.Signer);
        Assert.Equal(0, reading.ProductReads + reading.RevocationAsks);
        Assert.Equal(InstallerTrust.Outcome.NotSigned, Check(new Reading { Subject = null }).Outcome);   // accepted, nobody named
    }

    [Fact]
    public void OnlyAPlainRevokedAnswerIsAVeto()
    {
        Assert.Equal(InstallerTrust.Outcome.Revoked, Check(new Reading { Revoked = () => true }).Outcome);
        // An error while asking, and an authority that does not answer in time, never stop an update.
        Assert.True(Check(new Reading { Revoked = () => throw new InvalidOperationException("offline") }).Trusted);
        var never = new ManualResetEventSlim();
        try { Assert.True(Check(new Reading { Revoked = () => { never.Wait(); return true; } }).Trusted); }
        finally { never.Set(); }
    }

    [Fact]
    public void NoInspectorOrAnErrorInTheReadingTrustsNothing()
    {
        Assert.Equal(InstallerTrust.Outcome.Unsupported, InstallerTrust.Check("Setup.exe", "7.5.0", null).Outcome);
        var broken = new Reading { Product = null, Version = null };
        Assert.False(Check(broken).Trusted);
        Assert.False(InstallerTrust.Check("Setup.exe", "7.5.0", new Throwing()).Trusted);
    }

    private sealed class Throwing : InstallerTrust.IInspector
    {
        public (int Result, X500DistinguishedName? Subject) Verify(string path) => throw new UnauthorizedAccessException("locked");
        public (string? Name, string? Version) ProductOf(string path) => default;
        public bool IsRevoked(string path) => false;
    }
}
