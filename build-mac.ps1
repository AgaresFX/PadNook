<#
.SYNOPSIS
  Builds PadNook for macOS (Apple Silicon) from Windows: the webapp, the .NET server for osx-arm64 and the
  Xcode project, packed in PadNook-macOS.zip. On the Mac: unzip, open mac-shell/PadNook.xcodeproj, press Run.
.EXAMPLE
  .\build-mac.ps1
  .\build-mac.ps1 -SkipWeb      # reuse the last webapp build
#>
param(
    [switch]$SkipWeb,
    [string]$Zip = (Join-Path $PSScriptRoot 'PadNook-macOS.zip')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$shell = Join-Path $root 'mac-shell'

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

if (-not $SkipWeb) {
    Step "Webapp: compilazione (output in server\wwwroot)"
    Push-Location (Join-Path $root 'webapp')
    try {
        npm install --no-audit --no-fund
        if ($LASTEXITCODE) { throw "npm install non riuscito" }
        npm run build
        if ($LASTEXITCODE) { throw "Compilazione della webapp non riuscita" }
    }
    finally { Pop-Location }
}

Step "Server: pubblicazione per macOS arm64"
$serverOut = Join-Path $shell 'server'
if (Test-Path $serverOut) { Remove-Item $serverOut -Recurse -Force }
dotnet publish (Join-Path $root 'server-mac\PadNook.Mac.csproj') `
    -c Release `
    -r osx-arm64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -o $serverOut
if ($LASTEXITCODE) { throw "dotnet publish non riuscito" }
Get-ChildItem $serverOut -Include *.pdb, *.dbg -Recurse | Remove-Item -Force

$version = ([xml](Get-Content (Join-Path $root 'server-mac\PadNook.Mac.csproj'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

Step "Progetto Xcode"
python -X utf8 (Join-Path $shell 'tools\generate_xcodeproj.py') $version
if ($LASTEXITCODE) { throw "Generazione del progetto Xcode non riuscita" }

Step "ZIP"
# Python's zipfile, not Compress-Archive: it keeps the executable bit and uses forward slashes.
$py = @'
import os, sys, zipfile
root, shell, out = sys.argv[1], sys.argv[2], sys.argv[3]
skip_dirs = {'xcuserdata', 'DerivedData', 'build', '.DS_Store'}
with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
    for dirpath, dirs, files in os.walk(shell):
        dirs[:] = [d for d in dirs if d not in skip_dirs and d != '__pycache__']
        for f in files:
            full = os.path.join(dirpath, f)
            rel = os.path.relpath(full, root).replace(os.sep, '/')
            arc = 'PadNook-macOS/' + rel
            info = zipfile.ZipInfo.from_file(full, arc)
            executable = f == 'PadNookServer' or f.endswith('.dylib') or f.endswith('.sh')
            info.external_attr = ((0o100755 if executable else 0o100644) << 16)
            info.compress_type = zipfile.ZIP_DEFLATED
            with open(full, 'rb') as fh:
                z.writestr(info, fh.read())
print(out)
'@
$pyFile = Join-Path ([IO.Path]::GetTempPath()) 'padnook_zip.py'
Set-Content -Path $pyFile -Value $py -Encoding utf8
if (Test-Path $Zip) { Remove-Item $Zip -Force }
python -X utf8 $pyFile $root $shell $Zip
if ($LASTEXITCODE) { throw "Creazione dello ZIP non riuscita" }
Remove-Item $pyFile -Force

$size = [math]::Round((Get-Item $Zip).Length / 1MB, 1)
Write-Host "`nCreato: $Zip ($size MB)" -ForegroundColor Green
Write-Host "Sul Mac: decomprimi, apri PadNook-macOS/mac-shell/PadNook.xcodeproj e premi Run." -ForegroundColor Green
