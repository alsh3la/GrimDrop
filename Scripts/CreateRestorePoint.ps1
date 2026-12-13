# Grim › Maintenance › Create restore point.
# Run elevated by Grim. Creates a restore point of C:. Windows allows one restore point per 24 hours by default,
# so that limit is lifted for this one point and put back exactly as it was.
# Exit codes: 0 = created, 2 = System Protection is off, 1 = other error.

$ErrorActionPreference = 'Stop'
$key = 'HKLM:\Software\Microsoft\Windows NT\CurrentVersion\SystemRestore'
$name = 'SystemRestorePointCreationFrequency'
try {
    $old = (Get-ItemProperty $key -Name $name -ErrorAction SilentlyContinue).$name
    Set-ItemProperty $key -Name $name -Value 0 -Type DWord
    try {
        Checkpoint-Computer -Description 'Grim maintenance' -RestorePointType MODIFY_SETTINGS
    }
    finally {
        if ($null -eq $old) { Remove-ItemProperty $key -Name $name -ErrorAction SilentlyContinue }
        else { Set-ItemProperty $key -Name $name -Value $old -Type DWord }
    }
    exit 0
}
catch {
    if ("$_" -match 'disabled|turned off|0x80070422|0x81000001') { exit 2 }
    exit 1
}
