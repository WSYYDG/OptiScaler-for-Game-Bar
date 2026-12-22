# Wrapper for a manual install. install.ps1 sits inside the extracted folder, and its first-run
# certificate command interpolates that folder into a PowerShell command. A folder name with an
# apostrophe breaks that quoting (and can close the quote). install.ps1 is pinned by the widget's
# self-updater, so copy to a quote-free temp folder instead of changing the pinned script.

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$temp = $null
try {
    $run = Join-Path $here 'install.ps1'
    if ($here.Contains("'")) {
        # The user profile (and therefore %TEMP%) can also contain an apostrophe (e.g. O'Brien).
        # Fall back to ProgramData, then refuse rather than hand a still-quoted path to install.ps1.
        $base = [string]$env:TEMP
        if ($base.Contains("'")) { $base = [string]$env:ProgramData }
        if ([string]::IsNullOrWhiteSpace($base) -or $base.Contains("'")) {
            throw "无法找到不含单引号的临时目录。请把安装包解压到不含单引号的路径后重试。"
        }
        $temp = Join-Path $base ('OptiScaler-install-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $temp -Force | Out-Null
        Get-ChildItem -LiteralPath $here | Copy-Item -Destination $temp -Recurse -Force
        $run = Join-Path $temp 'install.ps1'
        if ($run.Contains("'")) { throw "临时目录仍包含单引号：$run" }
    }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $run
    $code = $LASTEXITCODE
}
finally {
    if ($temp -and (Test-Path -LiteralPath $temp)) {
        Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit $code
