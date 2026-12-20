# Builds a self-contained, portable Skywin for 64-bit Windows and zips it.
# Usage: powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 [-Runtime win-x64|win-arm64] [-WithMcp]
# Output: artifacts/Skywin-<version>-<runtime>.zip and its SHA-256 (for the winget manifest).
param([string]$Runtime = 'win-x64', [switch]$WithMcp)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot/.."
[xml]$props = Get-Content "$repo/Directory.Build.props"
$version = $props.Project.PropertyGroup.Version
$name = "Skywin-$version-$Runtime"
$out = "$repo/artifacts/$name"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }

dotnet publish "$repo/src/Skywin.App" -c Release -r $Runtime --self-contained true -o $out `
  -p:DebugType=none -p:PublishReadyToRun=true
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

# The MCP server (Skywin.Mcp.exe) is not in release zips yet; -WithMcp adds it (same folder, shared runtime files).
if ($WithMcp) {
  dotnet publish "$repo/src/Skywin.Mcp" -c Release -r $Runtime --self-contained true -o $out `
    -p:DebugType=none -p:PublishReadyToRun=true
  if ($LASTEXITCODE -ne 0) { throw "publish (MCP server) failed" }
}

Copy-Item "$repo/LICENSE", "$repo/README.md", "$repo/CHANGELOG.md" $out
$zip = "$repo/artifacts/$name.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "$out/*" -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
"{0}  {1:N1} MB  sha256 {2}" -f $zip, ((Get-Item $zip).Length / 1MB), $hash
$hash | Set-Content -Encoding ascii "$zip.sha256"
