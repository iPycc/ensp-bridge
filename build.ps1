#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$Test,
    [string]$Version = '1.2.0'
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '\Av?(?<display>(?<core>[0-9]{1,5}(?:\.[0-9]{1,5}){1,3})(?:-[a-z0-9-]+(?:\.[a-z0-9-]+)*)?)\z') {
    throw 'Use a version such as v1.2, 1.2.0 or v1.2.0-rc.1.'
}
$Version = $Matches.display
$parts = $Matches.core.Split('.')
foreach ($part in $parts) {
    if ([int]$part -gt 65534) {throw 'A .NET assembly version component cannot exceed 65534.'}
}
$assemblyVersion = [version](($parts + '0' + '0')[0..3] -join '.')
$installer = Join-Path $PSScriptRoot 'EnspBridge.exe'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$argList = @('-latest','-products','*','-requires','Microsoft.VisualStudio.Component.VC.Tools.x86.x64','Microsoft.VisualStudio.Component.VC.ATL','-property','installationPath')
$vs = & $vswhere @argList
$code = $LASTEXITCODE
if ($code -or !$vs) {throw 'Install MSVC x86 and C++ ATL in Visual Studio Installer.'}
$ver = (Get-Content -LiteralPath "$vs\VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt" -Raw).Trim()
$vc = "$vs\VC\Tools\MSVC\$ver"
$sdk = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots').KitsRoot10
$kit = (Get-ChildItem -LiteralPath "$sdk\Include" -Directory | Where-Object {Test-Path -LiteralPath "$($_.FullName)\um\Windows.h"} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).Name
$exe = "$vc\bin\Hostx64\x86\cl.exe"
$inc = @("$vc\include","$vc\atlmfc\include","$sdk\Include\$kit\ucrt","$sdk\Include\$kit\shared","$sdk\Include\$kit\um")
$lib = @("$vc\lib\x86","$vc\atlmfc\lib\x86","$sdk\Lib\$kit\ucrt\x86","$sdk\Lib\$kit\um\x86")
$out = "$PSScriptRoot\out"
if (!(Test-Path -LiteralPath $out)) {New-Item -ItemType Directory -Path $out | Out-Null}
Push-Location -LiteralPath $out
try {
    $common = @('/nologo','/MT','/EHsc','/W4','/O2','/utf-8','/std:c++17') + ($inc | ForEach-Object {"/I$_"})
    $link = @('/link','ole32.lib','oleaut32.lib','advapi32.lib','user32.lib','uuid.lib') + ($lib | ForEach-Object {"/LIBPATH:$_"})
    $argList = $common + @("$PSScriptRoot\src\labnet.cpp",'/LD','/Fe:LabNet.dll') + $link + @('iphlpapi.lib','ws2_32.lib','wininet.lib',"/DEF:$PSScriptRoot\src\labnet.def")
    & $exe @argList
    $code = $LASTEXITCODE
    if ($code) {throw "LabNet build failed ($code)"}
    $common += "$PSScriptRoot\src\bridge.cpp"
    $argList = $common + @('/LD','/Fe:VBox72.dll') + $link + @('/EXPORT:GetVBoxInstance=_GetVBoxInstance@0,@1','/EXPORT:DelVBoxInstance=_DelVBoxInstance@0,@2')
    & $exe @argList
    $code = $LASTEXITCODE
    if ($code) {throw "DLL build failed ($code)"}
    # The CLR requires numeric fields. Preserve a pre-release suffix in the product version.
    $attributes = @"
[assembly: System.Reflection.AssemblyVersion("$assemblyVersion")]
[assembly: System.Reflection.AssemblyInformationalVersion("$Version")]
"@
    Set-Content -LiteralPath "$out\Version.cs" -Value $attributes -Encoding utf8
    $exe = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $argList = @(
        '/nologo', '/target:exe', '/platform:x64', '/optimize+', '/codepage:65001',
        "/out:$installer", "$out\Version.cs",
        '/reference:System.Web.Extensions.dll', '/reference:System.Management.dll',
        '/resource:VBox72.dll,VBox72.dll', '/resource:LabNet.dll,LabNet.dll',
        "$PSScriptRoot\src\Launcher.cs", "$PSScriptRoot\src\Installation.cs", "$PSScriptRoot\src\Offline.cs",
        "$PSScriptRoot\src\Machines.cs", "$PSScriptRoot\src\Shortcuts.cs", "$PSScriptRoot\src\NativeInstall.cs",
        "$PSScriptRoot\src\HostNetwork.cs"
    )
    & $exe @argList
    $code = $LASTEXITCODE
    if ($code) {throw "EnspBridge build failed ($code)"}
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($installer))
    if ($assembly.GetName().Version.ToString() -ne $assemblyVersion -or
        [Diagnostics.FileVersionInfo]::GetVersionInfo($installer).ProductVersion -cne $Version) {
        throw 'The installer version does not match the requested version.'
    }
    foreach ($dll in 'VBox72.dll', 'LabNet.dll') {
        $compiled = [IO.File]::ReadAllBytes((Join-Path $out $dll))
        $resource = $assembly.GetManifestResourceStream($dll)
        if (!$resource) {throw "The installer is missing $dll."}
        $embedded = [IO.MemoryStream]::new()
        try {
            $resource.CopyTo($embedded)
            if (!$compiled.Length -or ![Linq.Enumerable]::SequenceEqual($compiled, $embedded.ToArray())) {
                throw "Embedded $dll differs from the compiled file."
            }
        } finally {
            $resource.Dispose()
            $embedded.Dispose()
        }
    }
    if ($Test) {
        $exe = "$vc\bin\Hostx64\x86\cl.exe"
        $argList = $common + @('/DBRIDGE_TEST','/Fe:check.exe') + $link
        & $exe @argList
        $code = $LASTEXITCODE
        if ($code) {throw "Test build failed ($code)"}
        $exe = "$out\check.exe"
        $argList = @()
        & $exe @argList
        $code = $LASTEXITCODE
        if ($code) {throw "Device COM check failed ($code)"}
    }
    # The original eNSP client requests VBox52.dll even when the bridge uses VirtualBox 7.2.
    Copy-Item -LiteralPath (Join-Path $out 'VBox72.dll') -Destination (Join-Path $out 'VBox52.dll')
    Copy-Item -LiteralPath $installer -Destination (Join-Path $out 'ensp-Bridge.exe')
    Write-Host "Built eNSP Bridge $Version. Release files: ensp-Bridge.exe, VBox52.dll, LabNet.dll."
} finally {Pop-Location}
