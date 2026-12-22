#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Source,
    [ValidateSet('Install','Offline','Check','Restore','Update','UserCopy')][string]$Action = 'Install'
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'EnspBridge.exe'
$mode = switch ($Action) {
    'Install' { '--in-place' }
    'Update' { '--in-place' }
    'UserCopy' { '--install' }
    default { '--' + $Action.ToLowerInvariant() }
}
$argList = @($mode)
if ($Source) {
    $argList += @('--source', (Resolve-Path -LiteralPath $Source).Path)
}
& $exe @argList
$code = $LASTEXITCODE
if ($Action -eq 'Offline' -and $code -eq 3) {
    Write-Warning '离线检查发现仍登记的实验克隆。请先检查上次实验的退出状态。'
    exit $code
}
if ($code) {throw "eNSP Bridge 操作失败，退出码为 $code。"}
