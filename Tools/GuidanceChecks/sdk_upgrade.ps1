[CmdletBinding()]
param(
    [string] $Base = 'HEAD',
    [string] $Project = (Join-Path $PSScriptRoot '../..')
)

$ErrorActionPreference = 'Stop'
# Packages are restored by vrc-get and not tracked, so compare the locked versions in the VPM manifest.
# The VPM resolver package provides VPM's version semantics.
$manifestFile = 'Packages/vpm-manifest.json'
$sdkName = 'com.vrchat.avatars'
$optimizerName = 'com.anatawa12.avatar-optimizer'
$resolverFile = 'Packages/com.vrchat.core.vpm-resolver/Editor/Dependencies/SemanticVersioning.dll'
function Get-LockedPackage([string] $Json, [string] $Name) {
    # PowerShell 7.3+ returns OrderedHashtable, which is an IDictionary but not a [hashtable].
    $locked = ($Json | ConvertFrom-Json -AsHashtable)['locked']
    if ($locked -is [System.Collections.IDictionary] -and $locked[$Name] -is [System.Collections.IDictionary]) {
        $locked[$Name]
    }
}
$commit = git -C $Project rev-parse --verify --end-of-options "$Base^{commit}"
if ($LASTEXITCODE) { throw "Unknown SDK comparison base: $Base" }
$before = git -C $Project show "${commit}:$manifestFile"
if ($LASTEXITCODE) { throw "Cannot read $manifestFile at $Base" }
$current = Get-Content -LiteralPath (Join-Path $Project $manifestFile) -Raw
$oldPin = (Get-LockedPackage ($before -join "`n") $sdkName).version
$newPin = (Get-LockedPackage $current $sdkName).version
if (!$oldPin -or !$newPin) { throw "Missing VRChat Avatars SDK version in the locked section of $manifestFile" }
if ($oldPin -ceq $newPin) { return }
$optimizer = Get-LockedPackage $current $optimizerName
$dependencies = $optimizer.dependencies
if ($dependencies -isnot [System.Collections.IDictionary] -or !$dependencies.Contains($sdkName)) { return }

$assembly = Join-Path $Project $resolverFile
if (!(Test-Path -LiteralPath $assembly)) {
    throw "Missing $resolverFile. Close Unity and VCC, then run: python -m Tools.VpmPackages.restore"
}
Add-Type -LiteralPath $assembly
$oldVersion = [SemanticVersioning.Version]::new($oldPin, $false)
$newVersion = [SemanticVersioning.Version]::new($newPin, $false)
if ($newVersion.CompareTo($oldVersion) -le 0) { return }
$declared = $dependencies[$sdkName]
if ([string]::IsNullOrWhiteSpace($declared)) { throw 'AAO declares an empty VRChat Avatars SDK range' }
$range = [SemanticVersioning.Range]::new($declared, $false)
if (!$range.IsSatisfied($newVersion, $false)) {
    throw "VRChat Avatars SDK upgrade $oldPin -> $newVersion is outside AAO $($optimizer.version) range $declared"
}
Write-Output "VRChat Avatars SDK $newVersion satisfies AAO $($optimizer.version) range $declared"
