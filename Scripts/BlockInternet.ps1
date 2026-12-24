# Grim > Maintenance > Internet access: blocks programs in Windows Firewall, or removes such blocks.
# Run elevated by Grim (Windows asks first). It only adds rules that block, and only removes rules that block.
#   Block: each line of ListFile is a program, or "program|folder" when a whole folder was chosen.
#   Allow: each line is the id of a firewall rule.
param(
    [Parameter(Mandatory = $true)][ValidateSet('Block', 'Allow')][string]$Action,
    [Parameter(Mandatory = $true)][string]$ListFile
)
$failed = 0
$lines = @(Get-Content -LiteralPath $ListFile -Encoding UTF8 | Where-Object { $_ })

if ($Action -eq 'Allow') {
    foreach ($id in $lines) {
        try {
            $rule = Get-NetFirewallRule -Name ([Management.Automation.WildcardPattern]::Escape($id)) -PolicyStore PersistentStore -ErrorAction Stop
            if ($rule.Action -ne 'Block') { $failed++; continue }
            $rule | Remove-NetFirewallRule -ErrorAction Stop
        } catch { $failed++ }
    }
    exit $failed
}

$policy = New-Object -ComObject HNetCfg.FwPolicy2
foreach ($line in $lines) {
    $program, $folder = $line -split '\|', 2
    if (-not (Test-Path -LiteralPath $program -PathType Leaf)) { $failed++; continue }
    foreach ($direction in 2, 1) {                     # out, then in
        try {
            $rule = New-Object -ComObject HNetCfg.FWRule
            $rule.Name = 'Grim: no internet - ' + [IO.Path]::GetFileName($program)
            if ($folder) { $rule.Description = $folder }
            $rule.ApplicationName = $program
            $rule.Direction = $direction
            $rule.Action = 0                           # block
            $rule.Profiles = 0x7fffffff                # every network
            $rule.Grouping = 'Grim'
            $rule.Enabled = $true
            $policy.Rules.Add($rule)
        } catch { $failed++ }
    }
}
exit $failed
