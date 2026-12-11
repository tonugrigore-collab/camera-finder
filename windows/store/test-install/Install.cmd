@echo off
rem Installs the TEST build of TotalCamFinder's Store package (before it is in the Store).
rem Asks for admin once: the test certificate has to be trusted on this PC.
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File \"%~dp0Install.ps1\"'"
