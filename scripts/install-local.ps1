[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [string]$SourceDir,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'OpenVantage\app'),
    [switch]$SkipShortcut,
    [switch]$StopRunning
)

$ErrorActionPreference = 'Stop'
if (-not $SourceDir) {
    $localExecutable = Join-Path $PSScriptRoot 'OpenVantage.exe'
    $SourceDir = if (Test-Path -LiteralPath $localExecutable -PathType Leaf) { $PSScriptRoot } else { Join-Path $PSScriptRoot '..\dist\OpenVantage-win-x64' }
}
$SourceDir = [System.IO.Path]::GetFullPath($SourceDir)
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
$sourceExecutable = Join-Path $SourceDir 'OpenVantage.exe'
if (-not (Test-Path -LiteralPath $sourceExecutable -PathType Leaf)) { throw "OpenVantage.exe was not found in source directory '$SourceDir'." }

$processes = @(Get-Process -Name 'OpenVantage' -ErrorAction SilentlyContinue)
if ($processes.Count -gt 0) {
    if (-not $StopRunning) { throw 'OpenVantage is running. Close it before installing, or pass -StopRunning to request that it be stopped.' }
    foreach ($process in $processes) {
        if ($PSCmdlet.ShouldProcess("OpenVantage process $($process.Id)", 'Stop')) { Stop-Process -Id $process.Id -ErrorAction Stop }
    }
    if (-not $WhatIfPreference -and @(Get-Process -Name 'OpenVantage' -ErrorAction SilentlyContinue).Count -gt 0) { throw 'OpenVantage is still running; installation was cancelled.' }
}

$dataRoot = Split-Path -Parent $InstallDir
$shortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\OpenVantage.lnk'
if ($PSCmdlet.ShouldProcess($InstallDir, 'Replace installed application binaries')) {
    if (Test-Path -LiteralPath $InstallDir) { Remove-Item -LiteralPath $InstallDir -Recurse -Force }
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    Get-ChildItem -LiteralPath $SourceDir -Force | Copy-Item -Destination $InstallDir -Recurse -Force
    $manifest = [ordered]@{
        Version = if (Test-Path -LiteralPath (Join-Path $InstallDir 'OpenVantage.exe')) { (Get-Item -LiteralPath (Join-Path $InstallDir 'OpenVantage.exe')).VersionInfo.ProductVersion } else { $null }
        InstalledAt = [DateTime]::UtcNow.ToString('o')
        InstallDir = $InstallDir
        ShortcutPath = if ($SkipShortcut) { $null } else { $shortcutPath }
    }
    $manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $InstallDir 'install-manifest.json') -Encoding utf8
}

if (-not $SkipShortcut -and $PSCmdlet.ShouldProcess($shortcutPath, 'Create or update Start Menu shortcut')) {
    $shortcutDirectory = Split-Path -Parent $shortcutPath
    New-Item -ItemType Directory -Path $shortcutDirectory -Force | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = Join-Path $InstallDir 'OpenVantage.exe'
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.Description = 'OpenVantage Lenovo laptop controls'
    $shortcut.Save()
}

Write-Host "OpenVantage installed to $InstallDir. User data in '$dataRoot' was preserved."
