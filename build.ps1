# Builds PadNook (Rust edition) for Windows.
# Requires: rustup (stable-x86_64-pc-windows-gnullvm) and llvm-mingw in %LOCALAPPDATA%.
# Usage: .\build.ps1            -> release build in dist\
#        .\build.ps1 -Debug     -> debug build in target\debug\ (with WebView2Loader.dll)
#        .\build.ps1 -SyncWeb   -> first build the webapp (webapp\ -> web\, needs Node.js)
param([switch]$Debug, [switch]$SyncWeb, [string]$CopyTo)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$llvm = Get-ChildItem "$env:LOCALAPPDATA" -Directory -Filter "llvm-mingw-*" | Sort-Object Name -Descending | Select-Object -First 1
if (-not $llvm) { throw "llvm-mingw non trovato in %LOCALAPPDATA%" }
$env:PATH = "$env:USERPROFILE\.cargo\bin;$($llvm.FullName)\bin;$env:PATH"

if ($SyncWeb) {
    Push-Location "$root\webapp"
    try {
        if (-not (Test-Path node_modules)) { npm ci; if ($LASTEXITCODE) { throw "npm ci non riuscito" } }
        npm run build
        if ($LASTEXITCODE) { throw "Compilazione della webapp non riuscita" }
    } finally { Pop-Location }
}

Push-Location $root
try {
    if ($Debug) { cargo build } else { cargo build --release }
    if ($LASTEXITCODE -ne 0) { throw "cargo build fallita" }
} finally { Pop-Location }

# The gnullvm build loads WebView2Loader.dll at runtime: it must sit next to the exe.
$loader = Get-ChildItem "$root\target\$(if ($Debug) {'debug'} else {'release'})\build" -Recurse -Filter WebView2Loader.dll -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\x64\\' } | Select-Object -First 1
if (-not $loader) {
    $loader = Get-ChildItem "$env:USERPROFILE\.cargo\registry\src" -Recurse -Filter WebView2Loader.dll -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match 'webview2-com-sys.*\\x64\\' } | Select-Object -First 1
}
if (-not $loader) { throw "WebView2Loader.dll non trovata" }

if ($Debug) {
    Copy-Item $loader.FullName "$root\target\debug\" -Force
    $out = "$root\target\debug"
} else {
    $out = "$root\dist"
    New-Item -ItemType Directory -Force $out | Out-Null
    Copy-Item "$root\target\release\padnook.exe" "$out\PadNook.exe" -Force
    Copy-Item $loader.FullName "$out\" -Force

    # PadNook-Setup.exe: the same exe (it carries the dll), named so that new users pick it.
    Copy-Item "$out\PadNook.exe" "$out\PadNook-Setup.exe" -Force

    # PadNook-Portable.zip: exe, dll and the empty "data" folder that keeps everything next to the exe.
    # Always from a clean folder, so no personal data ends up in the zip.
    $portable = "$root\target\PadNook-Portable"
    if (Test-Path $portable) { Remove-Item $portable -Recurse -Force }
    New-Item -ItemType Directory -Force "$portable\data" | Out-Null
    Copy-Item "$out\PadNook.exe", "$out\WebView2Loader.dll" $portable
    Compress-Archive -Path $portable -DestinationPath "$out\PadNook-Portable.zip" -Force
}

if ($CopyTo) {
    New-Item -ItemType Directory -Force $CopyTo | Out-Null
    Copy-Item "$out\$(if ($Debug) {'padnook.exe'} else {'PadNook.exe'})", "$out\WebView2Loader.dll" $CopyTo -Force
}
Write-Host "OK -> $out"
