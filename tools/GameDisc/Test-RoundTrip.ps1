param([string] $Dotnet = 'dotnet')

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$author = Join-Path $repo 'src/DiscImageStudio.Cli/bin/Release/net10.0/disc-image-studio.dll'
$reader = Join-Path $PSScriptRoot 'Reader/bin/Release/net48/Setup.exe'
$solver = Join-Path $repo 'src/DvdImageSolver/bin/Release/net10.0-windows/DvdImageSolver.dll'
$cover = Join-Path $repo 'src/DiscImageStudio.App/Assets/DiscImageStudio-256.png'
$work = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "GameDisc-test-$([guid]::NewGuid())")

try {
    $help = & $Dotnet $author --help | Out-String
    if ($LASTEXITCODE -ne 0 -or $help -notmatch 'dvd-pack ' -or $help -notmatch 'dvd-pack-preview ') {
        throw 'The GameDisc command catalog did not list both commands.'
    }
    & $Dotnet $author unknown 2>$null
    if ($LASTEXITCODE -ne 1) { throw 'The command catalog accepted an unknown command.' }

    $source = Join-Path $work.FullName 'drawing.iso'
    & $Dotnet $solver solve --image $cover --iso-output $source --total-sectors 512 --fill-sectors 512 --algorithm dispersion --fast-output true
    if ($LASTEXITCODE -ne 0) { throw 'Could not generate the source DVD drawing.' }

    $files = New-Item -ItemType Directory -Path (Join-Path $work.FullName 'files')
    $folder = New-Item -ItemType Directory -Path (Join-Path $files.FullName 'folder')
    $sample = Join-Path $folder.FullName 'payload.bin'
    $payload = [byte[]]::new(32775)
    [Random]::new(42).NextBytes($payload)
    [IO.File]::WriteAllBytes($sample, $payload)

    $attachment = Join-Path $work.FullName 'credits.txt'
    Set-Content -LiteralPath $attachment -Value 'Disc Image Studio'
    $replacement = Join-Path $work.FullName 'custom-reader.exe'
    [IO.File]::WriteAllBytes($replacement, [byte[]]([IO.File]::ReadAllBytes($reader) + 73))

    $cases = @(
        @{ Name = 'texture'; Size = 2048; Cross = $false; Options = @() },
        @{ Name = 'random-byte'; Size = 1; Cross = $false; Options = @('--placement', 'random', '--fragment-bytes', '1', '--reader', $replacement) },
        @{ Name = 'texture-cross'; Size = 97; Cross = $true; Options = @('--fragment-bytes', '97', '--cross-sector', 'true') },
        @{ Name = 'random-cross-sector-size'; Size = 2048; Cross = $true; Options = @('--placement', 'random', '--cross-sector', 'true') }
    )
    foreach ($case in $cases) {
        $mode = $case.Name
        $iso = Join-Path $work.FullName "$mode.iso"
        $png = Join-Path $work.FullName "$mode.png"
        $target = Join-Path $work.FullName "$mode-restored"
        $embeddedReader = if ($mode -eq 'random-byte') { $replacement } else { $reader }
        $options = $case.Options
        & $Dotnet $author dvd-pack $source $files.FullName $iso --add $attachment @options
        if ($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $iso).Length -ne (Get-Item -LiteralPath $source).Length) {
            throw "The $mode pack did not produce a DVD image of the expected size."
        }

        $image = [IO.BinaryReader]::new([IO.File]::OpenRead($iso))
        try {
            $image.BaseStream.Position = 23 * 2048
            $root = $image.ReadBytes(2048)
            $fileRecordOffset = $root[0] + $root[$root[0]]
            $lba = [BitConverter]::ToUInt32($root, $fileRecordOffset + 2)
            $length = [BitConverter]::ToInt32($root, $fileRecordOffset + 10)
            $image.BaseStream.Position = $lba * 2048
            $actualReader = Join-Path $work.FullName "$mode-setup.exe"
            [IO.File]::WriteAllBytes($actualReader, $image.ReadBytes($length))
            if ($case.Cross -and $case.Size -eq 2048) {
                $image.BaseStream.Position = ($lba + [int][Math]::Ceiling($length / 2048.0)) * 2048
                $payloadLba = $image.ReadUInt32()
                $seed = $image.ReadUInt32()
                $offset = 1 + $seed % 2047
                $image.BaseStream.Position = $payloadLba * 2048 + $offset
                if ($image.ReadUInt32() -ne 0x04034B50) {
                    throw 'The first full-size ZIP fragment was not written across the expected LBA boundary.'
                }
            }
        }
        finally { $image.Dispose() }
        if ((Get-FileHash -LiteralPath $actualReader).Hash -ne (Get-FileHash -LiteralPath $embeddedReader).Hash) {
            throw "The $mode ISO contains the wrong on-disc reader."
        }

        & $Dotnet $author dvd-pack-preview $iso $png $source
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $png) -or
            !(Test-Path -LiteralPath (Join-Path $work.FullName "$mode.before.png")) -or
            !(Test-Path -LiteralPath (Join-Path $work.FullName "$mode.difference.png"))) {
            throw "The $mode read-back preview did not produce the expected images."
        }
        $report = Get-Content -LiteralPath ([IO.Path]::ChangeExtension($png, '.json')) -Raw | ConvertFrom-Json
        if ($report.fragmentBytes -ne $case.Size -or $report.crossSector -ne $case.Cross -or
            $report.changedBytesOutsideDataAndMetadata -ne 0) {
            throw "The $mode read-back report does not match the requested placement."
        }

        $process = Start-Process -FilePath $actualReader -ArgumentList ('--extract-image "{0}" "{1}"' -f $iso, $target) -PassThru -Wait
        if ($process.ExitCode -ne 0) { throw "The $mode reader exited with $($process.ExitCode)." }
        if ((Get-FileHash -LiteralPath (Join-Path $target 'folder/payload.bin')).Hash -ne (Get-FileHash -LiteralPath $sample).Hash -or
            (Get-FileHash -LiteralPath (Join-Path $target 'credits.txt')).Hash -ne (Get-FileHash -LiteralPath $attachment).Hash) {
            throw "Extracted $mode files differ from the original files."
        }
    }

    Write-Output 'DVD post-processing routing, byte and cross-sector placement, previews, and recovery passed.'
}
finally {
    $targetPath = (Resolve-Path -LiteralPath $work.FullName).Path
    $tempPath = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\') + '\'
    if ($targetPath.StartsWith($tempPath, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path $targetPath -Leaf) -like 'GameDisc-test-*') {
        Remove-Item -LiteralPath $targetPath -Recurse -Force
    }
}
