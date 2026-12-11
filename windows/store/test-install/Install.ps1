# TotalCamFinder - install the TEST build of the Store package (MSIX).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
try {
    Write-Host "Trusting the TotalCamFinder test certificate on this PC..."
    Import-Certificate -FilePath (Join-Path $here 'TotalCamFinder-test.cer') -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    Write-Host "Installing TotalCamFinder (Store test build)..."
    Add-AppxPackage -Path (Join-Path $here 'TotalCamFinder-test.msix') -ForceUpdateFromAnyVersion
    Write-Host ""
    Write-Host "Done. Open 'TotalCamFinder' from the Start menu." -ForegroundColor Green
    Write-Host "Your normal TotalCamFinder (from TotalCamFinderSetup) stays installed too - they don't clash."
} catch {
    Write-Host ""
    Write-Host ("Install failed: " + $_.Exception.Message) -ForegroundColor Red
}
Read-Host "Press Enter to close"
