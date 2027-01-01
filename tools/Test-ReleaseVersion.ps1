#requires -Version 5.1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseVersion.ps1')
function Expect($inputVersion, $numeric, [string]$format = 'Compact', [switch]$legacy) {
    $v = Resolve-KiritoriReleaseVersion -Version $inputVersion -CalVerFormat $format -AllowLegacyVersion:$legacy
    if ($v.Version -cne $inputVersion -or $v.NumericVersion -cne $numeric -or
        $v.IsBeta -ne $inputVersion.Contains('-beta.')) { throw "Wrong normalization: $inputVersion" }
}
function Reject($inputVersion, [string]$format = 'Compact', [switch]$legacy) {
    $rejected = $false
    try { Resolve-KiritoriReleaseVersion -Version $inputVersion -CalVerFormat $format -AllowLegacyVersion:$legacy | Out-Null } catch { $rejected = $true }
    if (!$rejected) { throw "Accepted invalid release version: $inputVersion" }
}
Expect '27.105.1' '27.105.1.0'
Expect '27.105.1-beta.2147483647' '27.105.1.0'
Expect '28.229.65534' '28.229.65534.0'
Expect '27.1231.2' '27.1231.2.0'
Expect '27.0105.1-beta.1' '27.105.1.0' Padded
Expect '27.1231.2' '27.1231.2.0' Padded
Expect '1.8.0' '1.8.0.0' -legacy
Expect '1.8.1-beta.2' '1.8.1.0' -legacy
foreach ($bad in '27.0000.1','27.229.1','28.230.1','27.431.1','27.1301.1','27.1200.1','27.1232.1','27.105.0','27.105.01','27.105.65535','27.105.1-beta.0','27.105.1-beta.01','27.105.1-beta.2147483648','27.105.1-BETA.1','v27.105.1','27.105.1.0','27.105.1+other','27.105.1/foo','27.0105.1','1.8.0','65535.1.1') { Reject $bad }
Reject '27.105.1' Padded
Reject '27.1320.1' Compact -legacy
Reject '27.0105.1' Compact -legacy
Reject '01.8.0' Compact -legacy
Write-Output 'Release version policy: 33 checks passed.'
