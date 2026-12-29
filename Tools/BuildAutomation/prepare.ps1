# UBA runs this in the checkout before opening the Windows Editor.
[CmdletBinding()]
param(
    [switch] $CheckOnly,
    [string] $PythonArchive
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '../..')).FullName
Set-Location -LiteralPath $root
if (!$CheckOnly) {
    if ($env:BUILDER_OS -ne 'WINDOWS' -or !$env:PROJECT_DIRECTORY -or $env:UCB_BUILD_NUMBER -notmatch '^[0-9]+$') {
        throw 'Expected a disposable Windows UBA builder. Use -CheckOnly locally.'
    }
    if ((Get-Item -LiteralPath $env:PROJECT_DIRECTORY).FullName -ne $root) { throw 'Wrong UBA project root' }
    $inputs = @{}
    $required = @('BOOTH_WORKER_URL','TRITURBO_VPM_URL','TRITURBO_VPM_HEADER','AVATAR_RELEASE_BINDINGS','AVATAR_OVERLAY_URI')
    if (Test-Path -LiteralPath 'Packages/authoring-inputs.json') { $required += 'AVATAR_COMPANION_URI' }
    foreach ($name in $required) {
        $inputs[$name] = [Environment]::GetEnvironmentVariable($name)
        if ([string]::IsNullOrWhiteSpace($inputs[$name])) {
            throw "Missing protected UBA variable $name"
        }
        [Environment]::SetEnvironmentVariable($name, $null, 'Process')
    }
    foreach ($name in @('MEGA_FOLDER_LINK','CF_ACCESS_CLIENT_ID','CF_ACCESS_CLIENT_SECRET')) {
        $inputs[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $null, 'Process')
    }
}
if (Test-Path -LiteralPath '.git') {
    $pointers = @(git lfs ls-files | Where-Object { $_ -match '^[0-9a-f]+ - ' })
    if ($LASTEXITCODE -ne 0) { throw 'Cannot verify Git LFS checkout' }
    if ($pointers.Count) { throw "Git LFS is missing $($pointers.Count) files. Enable LFS in the UBA checkout." }
}

# Use the embeddable distribution to avoid changing the builder's Python or installing pip packages.
$work = Join-Path ([IO.Path]::GetTempPath()) ('avatar-uba-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$env:RUNNER_TEMP = $work
if (!$PythonArchive) {
    $PythonArchive = Join-Path $work 'python.zip'
    Invoke-WebRequest -UseBasicParsing -Uri 'https://www.python.org/ftp/python/3.14.11/python-3.14.11-embed-amd64.zip' -OutFile $PythonArchive
}
if ((Get-FileHash -LiteralPath $PythonArchive -Algorithm SHA256).Hash -ne '52b9775fe08eb7344068fb2ea161482cd78fdccbbe921603271cd60aaaec5964') {
    throw 'Python for UBA failed its SHA-256 check'
}
# Both UBA hooks share the checkout. Never open UBA's live DEVOPS_ENV from Windows PowerShell.
$runtime = if ($CheckOnly) { Join-Path $work 'python' } else {
    Join-Path $root "Builds/BuildAutomation/$env:UCB_BUILD_NUMBER/python"
}
Expand-Archive -LiteralPath $PythonArchive -DestinationPath $runtime
$search = Join-Path $runtime 'python314._pth'
[IO.File]::AppendAllText($search, [Environment]::NewLine + $root + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
# Cygwin can put GNU tar ahead of the Windows bsdtar needed to read nested RARs.
$env:PATH = "$runtime;$env:SystemRoot\System32;$env:PATH"
$python = Join-Path $runtime 'python.exe'
& $python -B -X utf8 -c "from compression import zstd; import sys; print('UBA Python', sys.version.split()[0])"
if ($LASTEXITCODE -ne 0) { throw 'Cannot load Python with Zstandard support' }
& $python -B -X utf8 -m Tools.AvatarRelease.build_tests --plan --targets ShinanoOptimized
if ($LASTEXITCODE -ne 0) { throw 'Invalid avatar selection or missing scene references' }

if (!$CheckOnly) {
    # UBA provides its own Editor and license. Install protected patches before VPM.
    if ($inputs.AVATAR_COMPANION_URI) {
        $env:AVATAR_COMPANION_URI = $inputs.AVATAR_COMPANION_URI
        try { & $python -B -X utf8 -m Tools.PublicProject.companion }
        finally {
            $env:AVATAR_COMPANION_URI = $null
        }
        if ($LASTEXITCODE -ne 0) { throw 'Authoring input verification failed' }
    }
    Write-Output 'Restoring locked VPM packages and applying the reviewed patches'
    $env:TRITURBO_VPM_URL = $inputs.TRITURBO_VPM_URL
    $env:TRITURBO_VPM_HEADER = $inputs.TRITURBO_VPM_HEADER
    try { & ./Tools/AvatarRelease/ci_windows.ps1 vpm }
    finally {
        $env:TRITURBO_VPM_URL = $null
        $env:TRITURBO_VPM_HEADER = $null
    }
    $env:BOOTH_WORKER_URL = $inputs.BOOTH_WORKER_URL
    $env:CF_ACCESS_CLIENT_ID = $inputs.CF_ACCESS_CLIENT_ID
    $env:CF_ACCESS_CLIENT_SECRET = $inputs.CF_ACCESS_CLIENT_SECRET
    $env:AVATAR_OVERLAY_URI = $inputs.AVATAR_OVERLAY_URI
    try { & $python -B -X utf8 -m Tools.UnityPackages.restore --no-cache }
    finally {
        $env:BOOTH_WORKER_URL = $null
        $env:CF_ACCESS_CLIENT_ID = $null
        $env:CF_ACCESS_CLIENT_SECRET = $null
        $env:AVATAR_OVERLAY_URI = $null
    }
    if ($LASTEXITCODE -ne 0) { throw 'BOOTH restore failed' }
    $env:AVATAR_RELEASE_BINDINGS = $inputs.AVATAR_RELEASE_BINDINGS
    $inputs.Clear()
    try { & $python -B -X utf8 -m Tools.AvatarRelease.bindings --from-env }
    finally { $env:AVATAR_RELEASE_BINDINGS = $null }
    if ($LASTEXITCODE -ne 0) { throw 'Missing or invalid protected avatar bindings' }
}
if ($CheckOnly) {
    & $python -B -X utf8 -m Tools.AvatarRelease.bindings --check
    if ($LASTEXITCODE -ne 0) { throw 'Avatar binding verification failed' }
    & $python -B -X utf8 -m Tools.VpmPackages.restore --check
    if ($LASTEXITCODE -ne 0) { throw 'VPM verification failed' }
}
& $python -B -X utf8 -m Tools.UnityPackages.restore --check
if ($LASTEXITCODE -ne 0) { throw 'BOOTH verification failed' }
Write-Output 'Verified the locked Windows avatar project before Editor startup.'
