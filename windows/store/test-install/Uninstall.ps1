# Remove the Camera Finder Store TEST build and its test certificate.
Get-AppxPackage -Name '*CameraFinder*' | Remove-AppxPackage
Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object { $_.FriendlyName -eq 'Camera Finder test' } | Remove-Item
Write-Host "Removed."; Read-Host "Press Enter to close"
