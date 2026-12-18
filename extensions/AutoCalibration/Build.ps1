[CmdletBinding()]
param(
    [switch]$WithoutAutoCalibration,
    [string]$DotNet = 'dotnet',
    [string]$ArtifactsDirectory = (Join-Path $PSScriptRoot '..\..\artifacts')
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).ProviderPath
$module = $PSScriptRoot
$enabled = !$WithoutAutoCalibration -and
    (Test-Path -LiteralPath (Join-Path $module 'AutoCalibration.targets') -PathType Leaf) -and
    (Test-Path -LiteralPath (Join-Path $module 'Core\DiscImageStudio.AutoCalibration.csproj') -PathType Leaf)
$variant = if ($enabled) { 'enabled' } else { 'stock' }
$artifacts = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsDirectory)
$publish = Join-Path $artifacts "$variant\win-x64"
$buildArtifacts = Join-Path $artifacts "build-$variant"
$project = Join-Path $source 'src\DiscImageStudio.App\DiscImageStudio.App.csproj'
$arguments = @(
    'publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-m:1',
    '--artifacts-path', $buildArtifacts, '-p:DebugSymbols=false', '-p:EnableCompressionInSingleFile=true', '-o', $publish
)
if ($enabled) {
    $arguments += '-p:VersionSuffix=discprobe.optional.1'
} elseif ($WithoutAutoCalibration) {
    $arguments += '-p:EnableExperimentalAutoCalibration=false'
}
& $DotNet @arguments
if ($LASTEXITCODE -ne 0) { throw "Disc Image Studio publish failed ($LASTEXITCODE)." }
$binary = Get-Item -LiteralPath (Join-Path $publish 'DiscImageStudio.exe')
$hash = (Get-FileHash -LiteralPath $binary.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath (Join-Path $publish 'DiscImageStudio.exe.sha256') -Value "$hash  DiscImageStudio.exe" -Encoding ascii
if ($enabled) {
    Copy-Item -LiteralPath (Join-Path $module 'Core\NOTICE') -Destination (Join-Path $publish 'AUTO-CALIBRATION-NOTICE.txt')
    Copy-Item -LiteralPath (Join-Path $module 'Core\LICENSE') -Destination (Join-Path $publish 'AUTO-CALIBRATION-LICENSE.txt')
}
$binary.FullName
