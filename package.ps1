<#
.SYNOPSIS
    Builds a portable TalkBuddy package (a folder and a zip in .\publish).

.DESCRIPTION
    Default: TalkBuddy and its online helper, self-contained for 64-bit Windows.

    -Offline          TalkBuddy only, for computers that never go online. Without the helper's exe,
                      TalkBuddy hides every online choice by itself.
    -WithEngines      Also copy the built-in chat engine (llama.cpp) and picture engine
                      (stable-diffusion.cpp) installed on this PC into engine\ and picture-engine\
                      next to TalkBuddy, so the package runs them with no helper at all. Their CUDA
                      builds carry NVIDIA's runtime files, which the classic engines also find.
    -WithCudaRuntime  Copy NVIDIA's runtime files (cudart, cuBLAS, cuBLASLt for CUDA 12 and 13) from
                      this PC's %LocalAppData%\TalkBuddy\CudaRuntime into cuda-runtime\, so the classic
                      engines can use an NVIDIA card. Not needed together with -WithEngines. The helper's
                      "Graphics card for the classic engines" card installs them on this PC first.
                      NVIDIA's CUDA licence lists these libraries as redistributable with an application.
    -WithVoice        Copy the voice files on this PC (%LocalAppData%\TalkBuddy\Voice: Kokoro's speaking
                      model and Whisper's listening models) into voice\ next to TalkBuddy, so talking
                      works with no helper. The helper's Voice card downloads them first.
    -NoZip            Leave the folder, skip the zip.

.EXAMPLE
    .\package.ps1 -Version 0.93
    .\package.ps1 -Version 0.93 -Offline -WithEngines
#>
param(
    [string]$Version = "dev",
    [switch]$Offline,
    [switch]$WithEngines,
    [switch]$WithCudaRuntime,
    [switch]$WithVoice,
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$name = "TalkBuddy-v$Version-win-x64"
if ($Offline) { $name += "-offline" }
$out = Join-Path $root "publish\$name"

function Write-Step($text) { Write-Host "== $text" -ForegroundColor Cyan }

# The engine TalkBuddy itself would run (EngineHost.FindServer / PictureEngineHost.FindServer), so the
# package carries the same one: the newest build first, then CUDA, Vulkan (ROCm for pictures), processor,
# and only then the newest folder. Keep these rules in step with those two methods.
function Get-BuildNumber($name, $kind) {
    if ($kind -eq 'chat') { if ($name -match '^b(\d+)') { return [int]$Matches[1] } }        # b12359-cuda13.5
    elseif ($name -match '^[^-]+-(\d+)(-|$)') { return [int]$Matches[1] }                     # master-1127-79dc7ca-cuda12
    return 0
}
function Get-KindRank($name, $kind) {
    if ($name -match 'cuda') { return 0 }
    if ($name -match 'vulkan') { return 1 }
    if ($kind -eq 'picture' -and $name -match 'rocm') { return 2 }
    if ($kind -eq 'picture') { return 3 } else { return 2 }
}
function Get-InstalledEngine($folder, $exe, $kind) {
    if (-not (Test-Path $folder)) { return $null }
    Get-ChildItem $folder -Directory |
        Where-Object { -not $_.Name.Contains('.installing') -and (Test-Path (Join-Path $_.FullName $exe)) } |
        Sort-Object @{ Expression = { Get-BuildNumber $_.Name $kind }; Descending = $true },
                    @{ Expression = { Get-KindRank $_.Name $kind }; Descending = $false },
                    @{ Expression = { $_.LastWriteTimeUtc }; Descending = $true } |
        Select-Object -First 1
}

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

Write-Step "Building TalkBuddy"
dotnet publish (Join-Path $root 'TalkBuddy.csproj') -c Release -r win-x64 --self-contained true -o $out -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "TalkBuddy didn't build." }

if (-not $Offline) {
    Write-Step "Building the online helper"
    dotnet publish (Join-Path $root 'TalkBuddyOnline\TalkBuddyOnline.csproj') -c Release -r win-x64 --self-contained true -o $out -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The online helper didn't build." }
}

if ($WithEngines) {
    Write-Step "Adding the built-in engines"
    $engine = Get-InstalledEngine (Join-Path $env:APPDATA 'TalkBuddy\Engine') 'llama-server.exe' 'chat'
    if (-not $engine) { throw "No built-in chat engine is installed on this PC. Install it with the online helper first." }
    Copy-Item $engine.FullName (Join-Path $out 'engine') -Recurse
    # Names the build, so TalkBuddy can tell it from (and prefer) a newer one the helper installs later (EngineChoice)
    Set-Content (Join-Path $out 'engine\build.txt') $engine.Name -Encoding ascii
    Write-Host "   chat engine: $($engine.Name)"
    $picture = Get-InstalledEngine (Join-Path $env:APPDATA 'TalkBuddy\PictureEngine') 'sd-server.exe' 'picture'
    if ($picture) {
        Copy-Item $picture.FullName (Join-Path $out 'picture-engine') -Recurse
        Set-Content (Join-Path $out 'picture-engine\build.txt') $picture.Name -Encoding ascii
        Write-Host "   picture engine: $($picture.Name)"
    }
    else { Write-Warning "No picture engine is installed on this PC, so the package paints with the classic engine." }
}

if ($WithCudaRuntime) {
    Write-Step "Adding NVIDIA's runtime for the classic engines"
    foreach ($major in 12, 13) {
        $src = Join-Path $env:LOCALAPPDATA "TalkBuddy\CudaRuntime\$major"
        $files = "cudart64_$major.dll", "cublas64_$major.dll", "cublasLt64_$major.dll"
        if (($files | Where-Object { -not (Test-Path (Join-Path $src $_)) }).Count -gt 0) {
            Write-Warning "No CUDA $major runtime in $src. The online helper's 'Graphics card for the classic engines' installs it."
            continue
        }
        $dst = Join-Path $out "cuda-runtime\$major"
        New-Item -ItemType Directory -Force $dst | Out-Null
        foreach ($f in $files) { Copy-Item (Join-Path $src $f) $dst }
        Write-Host "   CUDA $major"
    }
}

if ($WithVoice) {
    Write-Step "Adding the voice files"
    $voice = Join-Path $env:LOCALAPPDATA 'TalkBuddy\Voice'
    $files = @(Get-ChildItem $voice -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'kokoro*.onnx' -or $_.Name -like 'ggml-*.bin' })
    if ($files.Count -eq 0) { Write-Warning "No voice files in $voice. The online helper's Voice card downloads them." }
    else {
        $dst = Join-Path $out 'voice'
        New-Item -ItemType Directory -Force $dst | Out-Null
        foreach ($f in $files) { Copy-Item $f.FullName $dst; Write-Host "   $($f.Name)" }
    }
}

Write-Step "Tidying"
Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item
if (-not (Test-Path (Join-Path $out 'Souls\default.md'))) { throw "The Souls folder is missing from the package." }
if (-not (Test-Path (Join-Path $out 'TalkBuddy.exe'))) { throw "TalkBuddy.exe is missing from the package." }
if (-not (Test-Path (Join-Path $out 'THIRD-PARTY-NOTICES.txt')) -or -not (Test-Path (Join-Path $out 'Licenses\LGPL-2.1.txt'))) { throw "The licence notices are missing from the package." }
if (-not $Offline -and -not (Test-Path (Join-Path $out 'TalkBuddyOnline.exe'))) { throw "TalkBuddyOnline.exe is missing from the package." }

$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("   {0}: {1:N1} GB in {2:N0} files" -f $name, ($size / 1GB), (Get-ChildItem $out -Recurse -File).Count)

if (-not $NoZip) {
    Write-Step "Zipping"
    $zip = Join-Path $root "publish\$name.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($out, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Host ("   {0} ({1:N1} GB)" -f $zip, ((Get-Item $zip).Length / 1GB))
}
Write-Step "Done"
