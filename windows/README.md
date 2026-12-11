# TotalCamFinder — Windows app

C# / WinForms (.NET Framework 4.x), one self-contained `TotalCamFinder.exe`.

| Folder | What |
|---|---|
| `src/` | App source (`Setup.cs` = the classic installer stub), `app.manifest`, `app.ico`, IEEE OUI vendor list (`oui.txt.gz`, embedded) |
| `test/` | Console tests for discovery parsing / OUI / subnet math |
| `vendor/` | `ffmpeg.exe` (LGPL v3 build, UPX-packed for the classic installer) + licence notice |
| `store/` | Microsoft Store (MSIX) package: manifest template, `identity.json`, tile assets, icon sources, listing logos, test-install scripts |

**Build:** push to `main` → GitHub Actions `Build Windows app` (windows-latest, Roslyn `csc`) produces:
- `TotalCamFinderSetup` — classic installer (installs to `%LOCALAPPDATA%\TotalCamFinder`)
- `TotalCamFinder-Store-package` — unsigned `.msix` to upload in Partner Center (the Store signs it)
- `TotalCamFinder-Store-test-install` — the same package test-signed + `Install.cmd`, to try it before the Store
- `build-reports` — test output and Windows App Certification Kit report

**Store identity:** fill `store/identity.json` from Partner Center → Product identity. App version comes from `Version` in `src/MainForm.cs` (MSIX version `X.Y.Z.0`).
