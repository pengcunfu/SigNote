# Single-file publish for SuiLanNote.Server (Linux).
# Default is framework-dependent: one small executable, the target machine needs
# the ASP.NET Core Runtime 10.0.x installed (https://dotnet.microsoft.com/download/dotnet/10.0).
# Pass -SelfContained to bundle the runtime (~50 MB, no .NET install needed).
# Output: publish/server/<Runtime>/SuiLanNote.Server
# Usage: .\scripts\publish-server.ps1
#        .\scripts\publish-server.ps1 -Runtime linux-arm64
#        .\scripts\publish-server.ps1 -Runtime linux-x64 -OutputDir D:\out\server
#        .\scripts\publish-server.ps1 -SelfContained

param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$Runtime = 'linux-x64',

    [string]$OutputDir = '',

    [switch]$SelfContained,

    [switch]$NoCompression
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $root 'SuiLanNote.Server\SuiLanNote.Server.csproj'
$versionPath = Join-Path $root 'VERSION'

if (-not (Test-Path $project)) {
    Write-Error "Project not found: $project"
    exit 1
}

if (-not $OutputDir) {
    $OutputDir = Join-Path $root "publish\server\$Runtime"
}

$semver = '0.0.0'
if (Test-Path $versionPath) {
    $semver = (Get-Content $versionPath -Raw).Trim()
}

if (Test-Path $OutputDir) {
    try {
        Remove-Item -Path $OutputDir -Recurse -Force -ErrorAction Stop
    } catch {
        Write-Error "Unable to clean output directory: $OutputDir`n$($_.Exception.Message)"
        exit 1
    }
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$publishArgs = @(
    'publish', $project,
    '-c', $Configuration,
    '-r', $Runtime,
    '-o', $OutputDir,
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:InvariantGlobalization=true',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    "-p:Version=$semver",
    "-p:InformationalVersion=$semver"
)

if ($SelfContained) {
    $publishArgs += @('--self-contained', 'true')
} else {
    # --no-self-contained (NOT "--self-contained false"): PublishSingleFile=true
    # makes the SDK infer SelfContained=true, which would bundle the runtime.
    $publishArgs += '--no-self-contained'
}

if ($SelfContained -and -not $NoCompression) {
    # Compression is only supported for self-contained single-file bundles.
    $publishArgs += '-p:EnableCompressionInSingleFile=true'
}

Write-Host "[publish-server] dotnet $($publishArgs -join ' ')"
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    Write-Error 'dotnet publish failed'
    exit 1
}

Get-ChildItem -Path $OutputDir -Include '*.pdb', '*.xml' -Recurse |
    Remove-Item -Force -ErrorAction SilentlyContinue

$binary = Join-Path $OutputDir 'SuiLanNote.Server'
if (-not (Test-Path $binary)) {
    Write-Error "Publish output missing: $binary"
    exit 1
}

Write-Host ('[publish-server] {0} ({1:N1} MB)' -f $binary, ((Get-Item $binary).Length / 1MB))
exit 0
