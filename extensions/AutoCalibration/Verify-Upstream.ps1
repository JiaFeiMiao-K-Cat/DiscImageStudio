[CmdletBinding()]
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\..'),
    [string]$Archive = (Join-Path (Split-Path (Resolve-Path -LiteralPath $Source).ProviderPath -Parent) 'DiscImageStudio-1.8.0.zip'),
    [string]$ReportDirectory = (Join-Path $Source 'artifacts\verification')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Archive = (Resolve-Path -LiteralPath $Archive).ProviderPath
$Source = (Resolve-Path -LiteralPath $Source).ProviderPath
$hashes = [System.Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
$zip = [IO.Compression.ZipFile]::OpenRead($Archive)
try {
    foreach ($file in $zip.Entries) {
        if (!$file.Name) { continue }
        $folder, $relativePath = $file.FullName -split '/', 2
        if ($folder -ne 'DiscImageStudio-1.8.0' -or !$relativePath) {
            throw "Unexpected archive layout: $($file.FullName)"
        }
        $stream = $file.Open()
        try { $hashes.Add($relativePath, (Get-FileHash -InputStream $stream -Algorithm MD5).Hash) }
        finally { $stream.Dispose() }
    }
} finally {
    $zip.Dispose()
}

$comparison = foreach ($relativePath in ($hashes.Keys | Sort-Object)) {
    $target = Join-Path $Source $relativePath
    $actual = if (Test-Path -LiteralPath $target -PathType Leaf) { (Get-FileHash -LiteralPath $target -Algorithm MD5).Hash }
    [pscustomobject]@{
        Path = $relativePath
        ArchiveMD5 = $hashes[$relativePath]
        ProjectMD5 = $actual
        Status = if (!$actual) { 'Missing' } elseif ($actual -ne $hashes[$relativePath]) { 'Modified' } else { 'Identical' }
    }
}
$sourcePrefixLength = $Source.TrimEnd('\', '/').Length + 1
$additions = foreach ($file in (Get-ChildItem -LiteralPath $Source -Recurse -Force -File)) {
    $relativePath = $file.FullName.Substring($sourcePrefixLength).Replace('\', '/')
    if ($hashes.ContainsKey($relativePath) -or $relativePath -match '(^|/)(bin|obj|artifacts|\.git)/') { continue }
    [pscustomobject]@{
        Path = $relativePath
        ArchiveMD5 = $null
        ProjectMD5 = (Get-FileHash -LiteralPath $file.FullName -Algorithm MD5).Hash
        Status = 'Added'
    }
}

New-Item -ItemType Directory -Force -Path $ReportDirectory | Out-Null
$csv = Join-Path $ReportDirectory 'upstream-md5.csv'
(@($comparison) + @($additions) | Where-Object { $_ }) | Export-Csv -LiteralPath $csv -NoTypeInformation -Encoding utf8
$changed = @($comparison | Where-Object Status -eq 'Modified')
$missing = @($comparison | Where-Object Status -eq 'Missing')
$summary = [pscustomobject]@{
    Archive = $Archive
    ArchiveSHA256 = (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
    Source = $Source
    ArchiveFiles = $hashes.Count
    Identical = $hashes.Count - $changed.Count - $missing.Count
    Modified = $changed.Count
    Missing = $missing.Count
    Added = @($additions | ForEach-Object Path)
}
$summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $ReportDirectory 'upstream-md5-summary.json') -Encoding utf8
$summary
if ($changed.Count -or $missing.Count) { throw "Upstream file verification failed. See $csv" }
