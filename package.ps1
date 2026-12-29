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
    -ChatEngineOnly   Create only the optional chat-engine zip from the installed built-in engine.
    -PictureEngineOnly Create only the optional picture-engine zip from the installed built-in engine.
    -SlimOffline      Create TalkBuddy plus both built-in engines, without the online helper. Removes
                      non-Windows runtimes and the classic engines' CUDA backends so the zip stays under
                      GitHub's 2 GiB asset limit. Model and voice files are not included.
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
    [switch]$ChatEngineOnly,
    [switch]$PictureEngineOnly,
    [switch]$SlimOffline,
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$prefix = "TalkBuddy-v$Version"
$name = "$prefix-win-x64"
if ($Offline) { $name += "-offline" }
$out = Join-Path $root "publish\$name"

if ($SlimOffline) {
    if ($WithCudaRuntime) { throw "-SlimOffline already includes the engines' NVIDIA runtime files; don't combine it with -WithCudaRuntime." }
    $Offline = $true
    $name = "$prefix-win-x64-offline"
    $out = Join-Path $root "publish\$name"
}

if ($ChatEngineOnly -and $PictureEngineOnly) { throw "Choose either -ChatEngineOnly or -PictureEngineOnly, not both." }
if (($ChatEngineOnly -or $PictureEngineOnly) -and ($Offline -or $WithEngines -or $WithCudaRuntime -or $WithVoice -or $SlimOffline -or $NoZip)) {
    throw "Engine-only zips cannot be combined with app-package switches. Run one engine-only command at a time."
}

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

function New-EngineZip($source, $zipName, $folderName) {
    $publish = Join-Path $root 'publish'
    New-Item -ItemType Directory -Path $publish -Force | Out-Null
    $stage = Join-Path $publish (".engine-stage-" + [Guid]::NewGuid().ToString('N'))
    $zip = Join-Path $publish $zipName
    try {
        $folder = Join-Path $stage $folderName
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        foreach ($item in Get-ChildItem -LiteralPath $source.FullName -Force) {
            Copy-Item -LiteralPath $item.FullName -Destination $folder -Recurse -Force
        }
        Set-Content -LiteralPath (Join-Path $folder 'build.txt') $source.Name -Encoding ascii
        if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        $bytes = (Get-Item -LiteralPath $zip).Length
        if ($bytes -ge 2GB) { throw "$zipName is $($bytes / 1GB) GiB; GitHub requires each release asset to be under 2 GiB." }
        Write-Host ("   {0} ({1:N1} GB)" -f $zip, ($bytes / 1GB))
    }
    finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    }
}

if ($ChatEngineOnly) {
    $engine = Get-InstalledEngine (Join-Path $env:APPDATA 'TalkBuddy\Engine') 'llama-server.exe' 'chat'
    if (-not $engine) { throw "No built-in chat engine is installed on this PC. Install it with the online helper first." }
    New-EngineZip $engine "$prefix-chat-engine.zip" 'engine'
    return
}
if ($PictureEngineOnly) {
    $picture = Get-InstalledEngine (Join-Path $env:APPDATA 'TalkBuddy\PictureEngine') 'sd-server.exe' 'picture'
    if (-not $picture) { throw "No built-in picture engine is installed on this PC. Install it with the online helper first." }
    New-EngineZip $picture "$prefix-picture-engine.zip" 'picture-engine'
    return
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

if ($WithEngines -or $SlimOffline) {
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
    elseif ($SlimOffline) { throw "No built-in picture engine is installed on this PC. Install it with the online helper first." }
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

if ($SlimOffline) {
    Write-Step "Keeping only Windows runtimes and removing classic CUDA fallbacks"
    $runtimeRoot = Join-Path $out 'runtimes'
    if (Test-Path -LiteralPath $runtimeRoot) {
        foreach ($runtime in Get-ChildItem -LiteralPath $runtimeRoot -Directory | Where-Object { $_.Name -ne 'win-x64' }) {
            Remove-Item -LiteralPath $runtime.FullName -Recurse -Force
        }
        $nativeRoot = Join-Path $runtimeRoot 'win-x64\native'
        foreach ($cuda in 'cuda12', 'cuda13') {
            $classicCuda = Join-Path $nativeRoot $cuda
            if (Test-Path -LiteralPath $classicCuda) { Remove-Item -LiteralPath $classicCuda -Recurse -Force }
        }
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
    $zipBytes = (Get-Item -LiteralPath $zip).Length
    Write-Host ("   {0} ({1:N1} GB)" -f $zip, ($zipBytes / 1GB))
    if ($SlimOffline -and $zipBytes -ge 2GB) {
        throw "The slim offline zip is $($zipBytes / 1GB) GiB; GitHub requires each release asset to be under 2 GiB. Leave out optional voice files or reduce the bundled engines."
    }
}
Write-Step "Done"
