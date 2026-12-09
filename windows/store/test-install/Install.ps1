# CamScout - install the TEST build of the Store package (MSIX).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
try {
    Write-Host "Trusting the CamScout test certificate on this PC..."
    Import-Certificate -FilePath (Join-Path $here 'CamScout-test.cer') -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
    Write-Host "Installing CamScout (Store test build)..."
    Add-AppxPackage -Path (Join-Path $here 'CamScout-test.msix') -ForceUpdateFromAnyVersion
    Write-Host ""
    Write-Host "Done. Open 'CamScout' from the Start menu." -ForegroundColor Green
    Write-Host "Your normal CamScout (from CamScoutSetup) stays installed too - they don't clash."
} catch {
    Write-Host ""
    Write-Host ("Install failed: " + $_.Exception.Message) -ForegroundColor Red
}
Read-Host "Press Enter to close"
