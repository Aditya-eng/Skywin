# Publishing to winget

1. `powershell -ExecutionPolicy Bypass -File scripts/publish.ps1` → `artifacts/Skywin-<version>-win-x64.zip` and `.sha256`.
2. Create a GitHub release `v<version>` and attach the zip.
3. Put the hash from the `.sha256` file into `Aditya-eng.Skywin.installer.yaml` (`InstallerSha256`) and bump `PackageVersion` in all three files.
4. Check locally: `winget validate packaging/winget` and `winget install --manifest packaging/winget`.
5. Submit with `wingetcreate submit packaging/winget` (or a PR to microsoft/winget-pkgs).
