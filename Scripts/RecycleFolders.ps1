# Grim › Maintenance › Leftovers: moves the listed folders to the Recycle Bin.
# Run elevated by Grim, only for folders in ProgramData or Program Files (Windows asks first).
# Every path is checked to be a folder directly inside one of those places; anything else is skipped.
param([Parameter(Mandatory = $true)][string]$ListFile)

Add-Type -AssemblyName Microsoft.VisualBasic
$allowed = @($env:ProgramData, $env:ProgramFiles, ${env:ProgramFiles(x86)}) | Where-Object { $_ } |
    ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') }
$failed = 0

foreach ($path in Get-Content -LiteralPath $ListFile -Encoding UTF8) {
    $full = [IO.Path]::GetFullPath($path).TrimEnd('\')
    $parent = [IO.Path]::GetDirectoryName($full)
    if (-not ($allowed -contains $parent) -or -not (Test-Path -LiteralPath $full -PathType Container)) { $failed++; continue }
    try {
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($full, 'OnlyErrorDialogs', 'SendToRecycleBin')
    } catch { $failed++ }
}
exit $failed
