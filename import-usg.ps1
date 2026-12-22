#requires -Version 7.0
[CmdletBinding(DefaultParameterSetName='Import')]
param(
    [Parameter(ParameterSetName='Import')][string]$Image,
    [Parameter(Mandatory,ParameterSetName='Detach')][switch]$Detach
)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'EnspBridge.exe'
$mode = if ($Detach) {'--detach-usg'} else {'--import-usg'}
$argList = @('--quiet', $mode)
if ($Image) {
    $argList += (Resolve-Path -LiteralPath $Image).Path
}
& $exe @argList
$code = $LASTEXITCODE
if ($code) {throw "USG6000V 配置失败，退出码为 $code。"}
