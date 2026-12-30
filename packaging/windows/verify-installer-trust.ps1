<#
Judges a signed Setup by the updater's own rules (InstallerTrust.Judge) BEFORE the release is published.
The app runs a downloaded Setup only when those rules say Trusted, so a release whose Setup fails here
can update nobody. pwsh 7.6 or newer, from the release tree after the Release build:

  pwsh packaging/windows/verify-installer-trust.ps1 -Setup <signed Setup.exe> -Version 7.5.1

-Version is the release tag without its "v". Exit code 0 only for Trusted with a timestamp. The signature and the version
details are read here with PowerShell; the names and the version are judged by the app's code.
#>
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $Version,
    [string] $CoreDll = (Join-Path $PSScriptRoot '..\..\CCP.Core\bin\Release\net10.0\CCP.Core.dll')
)
$ErrorActionPreference = 'Stop'
trap { Write-Output "Could not check the Setup: $_"; exit 2 }
Add-Type -Path (Resolve-Path $CoreDll).Path
$file = (Resolve-Path -LiteralPath $Setup).Path
$signature = Get-AuthenticodeSignature -LiteralPath $file
$details = (Get-Item -LiteralPath $file).VersionInfo
$result = if ($signature.Status -eq 'Valid') { 0 } else { 1 }
$subject = if ($signature.SignerCertificate) { $signature.SignerCertificate.SubjectName } else { $null }
$verdict = [ConditioningControlPanel.Services.InstallerTrust]::Judge($result, $subject, $details.ProductName, $details.ProductVersion, $Version)
# A signature with no timestamp stops verifying the day the certificate expires, and from then on the
# updater on every PC would refuse this Setup: nobody could leave the release before it.
if ($verdict.Trusted -and -not $signature.TimeStamperCertificate) {
    Write-Output "NotTimestamped: the signature has no trusted timestamp. Sign again with the timestamp server. Do not publish it."
    exit 1
}
Write-Output ("{0}: {1} (signature status {2})" -f $verdict.Outcome, $verdict.Detail, $signature.Status)
if (-not $verdict.Trusted) {
    Write-Output "The updater would refuse this Setup for $Version. Do not publish it."
    exit 1
}
