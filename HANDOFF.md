# TotalCamFinder: full handoff (status as of Dec 17, 2026)

Read this first in any new chat. Owner: Grigore Tonu, Luton Security Inc., Ontario.
The app was named Camera Finder, then CamScout (Dec 9), and has been **TotalCamFinder** since Dec 10.

## Rules from Grigore
- Never change anything in his other apps (SongPerformance, TotalInvoice, TotalNotes, DoubleRec...). Only the SongPerformance chat may touch SongPerformance's repo or site.
- Cloudflare Worker "falling-union-9746" was NOT made by this app's chat. Don't delete or change it.
- No password cracking or login bypass for cameras. Never retry a rejected camera password.
- Claude must not accept agreements/terms, type his passwords or codes, or enter payment details. He clicks those himself.
- Fix known upcoming requirements right away, not later.

## What the app does
Finds IP cameras of every brand on the network and names the maker. Shows and changes their IP (Hikvision, Axis, Dahua, Reolink, ONVIF), runs a DHCP server, and opens the camera in the browser.
- Login button with saved logins: usernames are shown, passwords stay hidden (Windows DPAPI, Android Keystore AES-GCM). It remembers the last DHCP values.
- "More apps from us" (Android menu, Windows link) reads the shared list at totalnotes.pages.dev/apps.json; TotalCamFinder is left out of its own list.
- Projects (.cfproject, the same JSON on Windows and Android). They merge reports, merge cameras with the same MAC, mark an IP change in yellow and the same IP with a different MAC in red. The last project reopens at start.
- PDF/CSV reports.
- Android: an off-range dialog tells him to "set the tester's IP". His tester X9-MOVTADHS Pro (Android 7.1) has no root, so the app can't change the tester's IP or run DHCP on it.

## Code and builds
- Repo: github.com/tonugrigore-collab/camera-finder. Android is at the root, Windows (C# WinForms) is under `windows/`.
- CI (GitHub Actions):
  - `android.yml` builds the APK and an unsigned AAB → branch `apk`.
  - `windows.yml` builds the exe, the installer, the MSIX and the WACK test → branch `windows-dist`.
  - `android-shots.yml` takes emulator screenshots → branch `shots`.
- Android: package `com.totalcamfinder.app`, version 3.0.1 (versionCode 12), target SDK 36, Play Billing 8.0.0.
  - License: 7-day full trial, then the free version with limits until the `full_version` purchase. Debug builds are always full.
- Windows: `StoreLicense.cs` is built with /define:STORE. A Store trial gives the full app; after it, the paid features are gated by Gate() and a "Buy full version" link. Copies installed outside the Store are always full. `--demo shot.png` makes the Store screenshots.
- Store identity (`windows/store/identity.json`):
  - Name SongPerformance.TotalCamFinder
  - Publisher CN=92ECCE26-637B-4907-AF45-278958894E71
  - Display name SongPerformance (Grigore decided to keep this publisher name)
- **Android signing key:** `camscout-upload.jks`, alias `camscout-upload`. The password is in `README-KEEP-SAFE.txt`. Grigore has both files (sent Dec 10). They are NOT in GitHub. If they are lost, Play updates need an upload-key reset. Sign the AAB with jarsigner.
- Store pictures are in `store-assets/`:
  - feature graphic 1024x500
  - icon 512
  - phone screenshots: 1080x2160 for Play
  - Windows screenshot 1366x768

## Prices
- Windows: US$39.99 one-time, with a 7-day free trial.
- Android: free download, 7-day trial, US$14.99 one-time in-app purchase `full_version`.

## Websites and email
- Privacy page: https://totalcamfinder.pages.dev (Cloudflare Pages project "totalcamfinder", from `site/`).
- The old Cloudflare Pages project "camscout" can be deleted, but only with Grigore's OK.
- Support email (public): totalcamfinder@totalapps.app (since Dec 20, 2026; one address per app on the totalapps.app domain). Never change the Google sign-in accounts, only this public email.
- The listing texts are in the Claude Doc "launch kit": https://claude.ai/artifact/NqhqtpxShBn28rKkU2LVeD

## Microsoft Store: submission 1 filled in (Dec 22, 2026), waiting on Grigore
- Partner Center: TotalCamFinder, Store ID 9PDQLNRW2S83, sign in as admin@lutonsecurity.onmicrosoft.com.
- Done by Claude: price US$39.99 + 7-day time-limited trial, all markets; Properties (Utilities + tools, privacy URL, support totalcamfinder@totalapps.app / totalcamfinder.pages.dev); package TotalCamFinder-3.0.1.0.msix validated (Desktop); English listing (description, 8 features, short description, Windows screenshot); runFullTrust/allowElevation justifications.
- Left for Grigore: Age ratings (IARC questionnaire, his terms), then "Submit for certification".

## Google Play: LIVE (approved and published Dec 20, 2026)
- Store page: https://play.google.com/store/apps/details?id=com.totalcamfinder.app
- Account "Luton Apps", app id 4974739660281973458, "TotalCamFinder: IP Cameras", package com.totalcamfinder.app.
- Production release 12 (3.0.1) sent for review on Dec 20, all 176 countries, managed publishing OFF (goes live automatically once approved).
- Store listing, 5 phone screenshots (9:16), icon, feature graphic, content rating (Everyone / PEGI 3), data safety, contact totalcamfinder@totalapps.app: all done.
- In-app product `full_version` ("TotalCamFinder full version", purchase option `buy`) active at US$14.99 (CA$21.99).
- An internal testing draft (3.0.1) exists but has no testers.

## Update Dec 24, 2026 — 3.1.0 built (not in stores)
- 3.1.0 (Android build 14, Windows 3.1.0.0): app in EN/RO/RU/FR/ES. Language files: app/src/main/assets/i18n/*.json (also embedded in the Windows exe). Includes the 3.0.2 .222 browser-port fix.
- Files on Grigore's PC (Documents\My Apps\Camera Finder): TotalCamFinder-3.1.0.aab (signed), -3.1.0-tester.apk, -3.1.0-Setup.exe, -3.1.0.0.msix.
- Demo videos in Website\: TotalCamFinder-demo.mp4 (EN, Windows scene moved to the end) and totalcamfinder-{ro,ru,fr,es}.mp4 + .srt; captions in TotalCamFinder-demo-captions.md. Status.md there is kept current.
- Recording: branch demo-i18n (.github/demo/record.sh), output branch demo-out-i18n. Windows build now also runs when i18n files change.
- Microsoft: 3.0.1.0 still "In certification" (Dec 24, 00:55). Waiting on Grigore to test 3.1.0 and say whether to send it to the stores.

## Update Dec 29, 2026 — 3.2.0 in testing (all devices)
- 3.2.0 (Android build 15, Windows 3.2.0.0): finds and names every network device. Shared rules: app/src/main/assets/devicetypes.json (Windows embeds it as resource "devicetypes"). New code: Probes (BACnet Who-Is, EtherNet/IP List Identity, PROFINET DCP via Npcap on Windows, real mDNS reader, NetBIOS), Identify (web title, UPnP description, SNMP sysName), DeviceTypes. Android: deep sweep keeps hosts that answer ping/ports when the ARP table can't be read (no root); IPv6 answers ignored.
- 3.1.0 source is kept on branch release-3.1.0 (the signed 3.1.0 AAB is on Grigore's PC). Emulator scan test: branch scan-test -> scan-out.
- Test files on Grigore's PC: TotalCamFinder-3.2.0-tester.apk, TotalCamFinder-3.2.0-Setup.exe.
