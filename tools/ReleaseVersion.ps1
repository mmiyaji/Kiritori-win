# Release version policy shared by local and CI builds. Dates are explicit,
# independent of the build machine's time zone or clock.
function Resolve-KiritoriReleaseVersion {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Version,
        [ValidateSet('Padded','Compact')][string]$CalVerFormat = 'Compact',
        [switch]$AllowLegacyVersion
    )
    $match = [regex]::Match($Version, '\A(?<year>[0-9]{1,5})\.(?<date>[0-9]{1,5})\.(?<micro>[0-9]{1,5})(?:-beta\.(?<beta>[1-9][0-9]{0,9}))?\z')
    if (!$match.Success) { throw 'Specify YY.<M*100+D>.MICRO (e.g. 27.105.1), optionally -beta.N.' }
    $parts = @('year','date','micro' | ForEach-Object { $match.Groups[$_].Value })
    $numbers = @($parts | ForEach-Object { [int]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) })
    if (@($numbers | Where-Object { $_ -gt 65534 }).Count) { throw 'Numeric version components must be at most 65534.' }
    $beta = $match.Groups['beta'].Value
    if ($beta -and [long]$beta -gt [int]::MaxValue) { throw 'Beta revision exceeds Int32.MaxValue.' }

    $isCalVer = $parts[0].Length -eq 2 -and $parts[1].Length -in 3,4
    if ($isCalVer) {
        $month = [int][Math]::Floor($numbers[1] / 100)
        $day = $numbers[1] % 100
        if ($month -lt 1 -or $month -gt 12 -or $day -lt 1 -or
            $day -gt [DateTime]::DaysInMonth(2000 + $numbers[0], $month)) { throw 'Invalid calendar date in version.' }
        $dateText = if ($CalVerFormat -eq 'Padded') { $numbers[1].ToString('D4', [Globalization.CultureInfo]::InvariantCulture) } else { [string]$numbers[1] }
        if ($parts[1] -cne $dateText -or $numbers[2] -lt 1 -or $parts[2] -cne [string]$numbers[2]) {
            throw "Use the selected $CalVerFormat CalVer spelling and a positive, unpadded MICRO."
        }
    } else {
        if (!$AllowLegacyVersion -or $parts[0] -cne [string]$numbers[0] -or
            $parts[1] -cne [string]$numbers[1] -or $parts[2] -cne [string]$numbers[2]) {
            throw 'Legacy numeric versions require -AllowLegacyVersion; new releases use CalVer.'
        }
    }
    $base = $parts -join '.'
    [pscustomobject]@{
        Version = $Version
        BaseVersion = $base
        NumericVersion = ($numbers -join '.') + '.0'
        IsBeta = [bool]$beta
        Format = if ($isCalVer) { $CalVerFormat } else { 'Legacy' }
    }
}
