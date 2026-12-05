[CmdletBinding()]
param(
    [string]$Version = '1.1.0',
    [string]$OutputDir = 'dist\OpenVantage-win-x64',
    [switch]$SkipBinReleaseSync
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$outputDirectory = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $repoRoot $OutputDir }
$versionMetadata = @("-p:Version=$Version", "-p:AssemblyVersion=$Version.0", "-p:FileVersion=$Version.0")

if (-not $SkipBinReleaseSync) {
    dotnet build (Join-Path $repoRoot 'OpenVantage.csproj') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit code $LASTEXITCODE." }
}

$runtimeArguments = @(
    '-c', 'Release',
    '-r', 'win-x64',
    '--self-contained', 'false',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=none',
    '-p:DebugSymbols=false',
    '-p:ValidateExecutableReferencesMatchSelfContained=false',
    '-o', $outputDirectory
) + $versionMetadata

if (Test-Path -LiteralPath $outputDirectory) { Remove-Item -LiteralPath $outputDirectory -Recurse -Force }
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null

dotnet publish (Join-Path $repoRoot 'CliHost\OpenVantage.Cli.csproj') @runtimeArguments -p:BuildingStandaloneCli=true
if ($LASTEXITCODE -ne 0) { throw "CLI publish failed with exit code $LASTEXITCODE." }

dotnet publish (Join-Path $repoRoot 'OpenVantage.csproj') @runtimeArguments -p:BuildingStandaloneCli=true
if ($LASTEXITCODE -ne 0) { throw "OpenVantage publish failed with exit code $LASTEXITCODE." }

foreach ($relativePath in @('README.md', 'scripts\install-local.ps1', 'scripts\uninstall-local.ps1', 'docs\DEPLOYMENT.md')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $relativePath) -Destination $outputDirectory -Force
}

$sha256 = [System.Security.Cryptography.SHA256]::Create()
try {
    $executables = @('OpenVantage.exe', 'OpenVantage.Cli.exe') | ForEach-Object {
        $path = Join-Path $outputDirectory $_
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Expected published executable was not found: $path" }
        $stream = [System.IO.File]::OpenRead($path)
        try {
            $hashBytes = $sha256.ComputeHash($stream)
            $hashHex = ([System.BitConverter]::ToString($hashBytes)).Replace('-', '').ToLowerInvariant()
        } finally {
            $stream.Dispose()
        }
        [pscustomobject]@{ Path = $path; Hash = $hashHex }
    }
} finally {
    $sha256.Dispose()
}
$manifestLines = $executables | ForEach-Object { '{0} *{1}' -f $_.Hash, (Split-Path -Leaf $_.Path) }
Set-Content -LiteralPath (Join-Path $outputDirectory 'SHA256SUMS.txt') -Value $manifestLines -Encoding ascii

Write-Host ''
Write-Host 'Published artifacts:'
Write-Host ('{0,-30} {1,12} {2}' -f 'Filename', 'Size (bytes)', 'SHA-256')
Write-Host ('{0,-30} {1,12} {2}' -f ('-' * 30), ('-' * 12), ('-' * 64))
foreach ($artifact in $executables) {
    $file = Get-Item -LiteralPath $artifact.Path
    Write-Host ('{0,-30} {1,12:N0} {2}' -f $file.Name, $file.Length, $artifact.Hash)
}
