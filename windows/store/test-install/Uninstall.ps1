# Remove the TotalCamFinder Store TEST build and its test certificate.
Get-AppxPackage -Name '*TotalCamFinder*' | Remove-AppxPackage
Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object { $_.FriendlyName -eq 'TotalCamFinder test' } | Remove-Item
Write-Host "Removed."; Read-Host "Press Enter to close"
