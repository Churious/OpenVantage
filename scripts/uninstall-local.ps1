[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'OpenVantage\app'),
    [switch]$RemoveUserData
)

$ErrorActionPreference = 'Stop'
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
$dataRoot = Split-Path -Parent $InstallDir
$shortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\OpenVantage.lnk'
$runKeyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$settingsKeyPath = 'HKCU:\Software\OpenVantage'

if (@(Get-Process -Name 'OpenVantage' -ErrorAction SilentlyContinue).Count -gt 0) {
    throw 'OpenVantage is running. Close it before uninstalling.'
}

if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) {
    if ($PSCmdlet.ShouldProcess($shortcutPath, 'Remove Start Menu shortcut')) { Remove-Item -LiteralPath $shortcutPath -Force }
}

if (Test-Path -LiteralPath $runKeyPath) {
    $runProperties = Get-ItemProperty -LiteralPath $runKeyPath
    if ($runProperties.PSObject.Properties.Name -contains 'OpenVantage' -and $PSCmdlet.ShouldProcess("$runKeyPath\OpenVantage", 'Remove auto-start entry')) {
        Remove-ItemProperty -LiteralPath $runKeyPath -Name 'OpenVantage' -Force
    }
}

if (Test-Path -LiteralPath $InstallDir) {
    if ($PSCmdlet.ShouldProcess($InstallDir, 'Remove installed application')) { Remove-Item -LiteralPath $InstallDir -Recurse -Force }
}

if ($RemoveUserData) {
    if (Test-Path -LiteralPath $dataRoot) {
        if ($PSCmdlet.ShouldProcess($dataRoot, 'Remove OpenVantage user data')) { Remove-Item -LiteralPath $dataRoot -Recurse -Force }
    }
    if (Test-Path -LiteralPath $settingsKeyPath) {
        if ($PSCmdlet.ShouldProcess($settingsKeyPath, 'Remove OpenVantage user settings registry key')) { Remove-Item -LiteralPath $settingsKeyPath -Recurse -Force }
    }
} else {
    Write-Host "User data was preserved in $dataRoot. Pass -RemoveUserData to remove it."
}
