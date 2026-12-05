# Read-only elevated hardware dump for ThinkBook 14 G9 AHP (21V0)
# Run in an Administrator PowerShell:
#   powershell -ExecutionPolicy Bypass -File .\scripts\probe-admin.ps1

$repoRoot = Split-Path -Parent $PSScriptRoot
$outFile = Join-Path $repoRoot 'docs\hardware-admin-dump.txt'
$lines = [System.Collections.Generic.List[string]]::new()

function Log([string]$s) {
    $lines.Add($s)
    Write-Output $s
}

Log "=== LENOVO_GAMEZONE_DATA (READ-ONLY) ==="
$gz = Get-CimInstance -Namespace root\WMI -ClassName LENOVO_GAMEZONE_DATA -ErrorAction SilentlyContinue | Select-Object -First 1
if ($gz) {
    $gzClass = Get-CimClass -Namespace root\WMI -ClassName LENOVO_GAMEZONE_DATA
    foreach ($m in $gzClass.CimClassMethods) {
        if ($m.Name -match '^(Get|IsSupport)') {
            $inParams = @($m.Parameters | Where-Object { $_.Qualifiers['in'] })
            if ($inParams.Count -eq 0) {
                try {
                    $res = Invoke-CimMethod -InputObject $gz -MethodName $m.Name -ErrorAction Stop
                    $vals = ($res.PSObject.Properties | Where-Object { $_.Name -ne 'PSComputerName' } | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', '
                    Log "  $($m.Name)() => $vals"
                } catch {
                    Log "  $($m.Name)() => ERR: $($_.Exception.Message)"
                }
            }
        }
    }
} else {
    Log "  No instance found."
}

Log "`n=== LENOVO_CAPABILITY_DATA_00 ==="
$caps = Get-CimInstance -Namespace root\WMI -ClassName LENOVO_CAPABILITY_DATA_00 -ErrorAction SilentlyContinue
if ($caps) {
    foreach ($c in $caps) {
        Log ("  IDs=0x{0:X8} Capability=0x{1:X8} DefaultValue=0x{2:X8}" -f $c.IDs, $c.Capability, $c.DefaultValue)
    }
} else {
    Log "  No instances found."
}

Log "`n=== LENOVO_BIOS_SETTING ==="
$bios = Get-CimInstance -Namespace root\WMI -ClassName Lenovo_BiosSetting -ErrorAction SilentlyContinue
if ($bios) {
    foreach ($b in $bios) {
        if ($b.CurrentSetting) { Log "  $($b.CurrentSetting)" }
    }
} else {
    Log "  No instances found."
}

Log "`n=== LENOVO_INTERNAL_PANEL_REFRESH_RATE_DATA ==="
$panel = Get-CimInstance -Namespace root\WMI -ClassName LENOVO_INTERNAL_PANEL_REFRESH_RATE_DATA -ErrorAction SilentlyContinue
if ($panel) {
    foreach ($p in $panel) {
        $vals = ($p.PSObject.Properties | Where-Object { $_.Name -notin @('Active','InstanceName','CimClass','CimInstanceProperties','CimSystemProperties','PSComputerName') } | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', '
        Log "  $vals"
    }
}

$lines | Set-Content -Path $outFile -Encoding UTF8
Write-Output "`nSaved to: $outFile"
