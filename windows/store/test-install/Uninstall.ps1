# Remove the CamScout Store TEST build and its test certificate.
Get-AppxPackage -Name '*CamScout*' | Remove-AppxPackage
Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object { $_.FriendlyName -eq 'CamScout test' } | Remove-Item
Write-Host "Removed."; Read-Host "Press Enter to close"
