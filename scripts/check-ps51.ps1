# Run with Windows PowerShell 5.1. Fails if any repository PowerShell script
# does not parse, including UTF-8-without-BOM breakage from non-ASCII text.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scripts = Get-ChildItem -LiteralPath $root -Recurse -File -Filter '*.ps1' |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
$bad = 0
foreach ($script in $scripts) {
    $errors = $null
    [System.Management.Automation.Language.Parser]::ParseFile(
        $script.FullName, [ref]$null, [ref]$errors) | Out-Null
    if ($errors.Count -gt 0) {
        $bad++
        Write-Host ("FAIL " + $script.FullName)
        $errors | Select-Object -First 3 | ForEach-Object { Write-Host ("  " + $_.Message) }
    }
}
if ($bad -gt 0) {
    Write-Host ("PowerShell 5.1 parse failed for " + $bad + " script(s).")
    exit 1
}
Write-Host ("PowerShell 5.1 parse OK: " + $scripts.Count + " script(s).")
exit 0
