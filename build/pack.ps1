<#
.SYNOPSIS
Builds the Windows installer and update files of one Melange version (docs/architecture/12-releases.md).

.DESCRIPTION
Runs on Windows, and with PowerShell on Linux or macOS. When the output folder holds the previous version's files, a
small update from it is made as well.

.EXAMPLE
build/pack.ps1 -Version 0.2.0
#>
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')] [string] $Version,
    [string] $OutputDir = "$PSScriptRoot/../artifacts/releases",
    # Where installed copies look for updates, when not the address in Melange.App.csproj (to try updates locally).
    [string] $UpdateUrl,
    # Markdown shown as this version's notes.
    [string] $ReleaseNotes
)

$ErrorActionPreference = 'Stop'

function Invoke-Checked {
    & $args[0] $args[1..($args.Count - 1)]
    if ($LASTEXITCODE -ne 0) { throw "$($args[0]) $($args[1]) failed with exit code $LASTEXITCODE." }
}

$root = (Resolve-Path "$PSScriptRoot/..").Path
$publish = Join-Path $root "artifacts/publish/$Version"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

$extra = @()
if ($UpdateUrl) { $extra += "-p:UpdateUrl=$UpdateUrl" }

Push-Location $root
try {
    # Self-contained: nobody has to install .NET first.
    Invoke-Checked dotnet publish src/Melange.App --configuration Release --runtime win-x64 --self-contained `
        "-p:Version=$Version" --output $publish @extra

    $pack = @(
        '--packId', 'MelangeApp',            # The folder in %LOCALAPPDATA%; not "Melange", where autosaves are (AppFolders).
        '--packTitle', 'Melange',
        '--packAuthors', 'Melange contributors',
        '--packVersion', $Version,
        '--packDir', $publish,
        '--mainExe', 'Melange.exe',
        '--icon', 'assets/branding/melange.ico',
        '--exclude', '.*\.(pdb|xml)$',
        '--runtime', 'win-x64',
        '--outputDir', $OutputDir
    )
    if ($ReleaseNotes) { $pack += '--releaseNotes', $ReleaseNotes }

    Invoke-Checked dotnet tool restore
    Invoke-Checked dotnet vpk '[win]' pack @pack
}
finally {
    Pop-Location
}
