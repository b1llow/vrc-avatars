# Bootstrap disposable Windows workers. Editor installation and licensing are GitHub-only.
param([Parameter(Mandatory)][ValidateSet('mega','vpm','editor','activate','return')] [string] $Step)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Get-PinnedTool([string] $Uri, [string] $Output, [string] $Digest) {
    # UBA can run the package steps under Windows PowerShell 5.1.
    $retry = @{}
    if ($PSVersionTable.PSVersion.Major -ge 7) { $retry.MaximumRetryCount = 2 }
    Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $Output @retry
    if ((Get-FileHash -LiteralPath $Output -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected SHA-256 for $Output. Check the upstream release before updating the pin."
    }
}

function Assert-UnitySignature([string] $Path) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Unity Technologies') {
        throw 'Invalid Unity executable signature'
    }
}

function Test-OpenRLRuntime {
    # Unity.dll loads OpenRL.dll, which imports the x64 Visual C++ 2010 SP1 runtime.
    foreach ($name in @('msvcp100.dll','msvcr100.dll')) {
        $file = Join-Path ([Environment]::SystemDirectory) $name
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { return $false }
        if ((Get-Item -LiteralPath $file).VersionInfo.FileVersionRaw -lt [version]'10.0.40219.325') { return $false }
    }
    return $true
}

function Install-OpenRLRuntime {
    # Restoring Editor/ does not repeat the installer's system-wide prerequisites.
    if (Test-OpenRLRuntime) {
        Write-Output 'Verified existing Visual C++ 2010 SP1 x64 runtime for OpenRL'
        return
    }
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:RUNNER_TEMP -or ![Environment]::Is64BitProcess) {
        throw 'Missing VC++ 2010 SP1 x64 runtime. Automatic installation is limited to disposable Windows runners.'
    }
    Write-Output 'Missing Visual C++ 2010 SP1 x64 runtime for OpenRL. Installing the pinned Microsoft package.'
    # Microsoft.VCRedist.2010.x64 10.0.40219, MFC security update, Microsoft Download Center 26999.
    $package = [guid]::ParseExact('165255E710144D0AB094B6A430A6BFFC', 'N').ToString('D').ToUpperInvariant()
    $url = "https://download.microsoft.com/download/1/6/5/$package/vcredist_x64.exe"
    $installer = Join-Path $env:RUNNER_TEMP 'OpenRL-vcredist_x64.exe'
    Get-PinnedTool $url $installer 'f3b7a76d84d23f91957aa18456a14b4e90609e4ce8194c5653384ed38dada6f3'
    $signature = Get-AuthenticodeSignature -LiteralPath $installer
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation') {
        throw 'Invalid Microsoft VC++ runtime signature'
    }
    $setup = Start-Process -FilePath $installer -ArgumentList '/quiet','/norestart' -WindowStyle Hidden -Wait -PassThru
    if ($setup.ExitCode -notin @(0, 3010) -or !(Test-OpenRLRuntime)) {
        throw "Could not verify the Visual C++ 2010 SP1 x64 runtime after setup ($($setup.ExitCode))"
    }
    Write-Output 'Verified Visual C++ 2010 SP1 x64 runtime for OpenRL after installation'
}

function Install-Editor {
    $project = Get-Content -LiteralPath 'ProjectSettings/ProjectVersion.txt' -Raw
    if ($project -notmatch 'm_EditorVersionWithRevision: (\d+\.\d+\.\d+[fp]\d+) \(([a-f0-9]{12})\)') {
        throw 'Missing Unity version and revision pin'
    }
    $version = $Matches[1]
    $revision = $Matches[2]
    $destination = Join-Path $env:RUNNER_TEMP 'UnityEditor'
    $exe = Join-Path $destination 'Editor/Unity.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
        $installer = Join-Path $env:RUNNER_TEMP 'UnitySetup64.exe'
        $url = "https://download.unity3d.com/download_unity/$revision/Windows64EditorInstaller/UnitySetup64-$version.exe"
        Write-Output "Downloading Unity $version"
        curl.exe --fail --location --proto '=https' --retry 2 --silent --show-error --output $installer $url
        if ($LASTEXITCODE) { throw 'Unity download failed' }
        Assert-UnitySignature $installer
        Write-Output "Installing signed Unity $version"
        $setup = Start-Process -FilePath $installer -ArgumentList '/S',"/D=$destination" -WindowStyle Hidden -Wait -PassThru
        if ($setup.ExitCode -ne 0) { throw 'Unity installation failed' }
        Remove-Item -LiteralPath $installer
    }
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Unity.exe missing after setup' }
    Assert-UnitySignature $exe
    $actual = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
    if ($actual -ne "${version}_$revision") { throw "Unexpected Unity Editor version $actual" }
    foreach ($library in @('Unity.dll','OpenRL.dll','OpenRL_pthread.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $destination "Editor/$library") -PathType Leaf)) {
            throw "Missing Editor dependency $library"
        }
    }
    Install-OpenRLRuntime
    Write-Output "Verified Windows Editor $actual"
    Get-PSDrive -PSProvider FileSystem | Select-Object Name,Free
    "UNITY_EXE=$exe" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
}

function Set-SerialLicense([bool] $Release) {
    # The license command must not open or execute the checked-out project.
    $arguments = @('-quit','-batchmode','-nographics','-logFile',(Join-Path $env:RUNNER_TEMP 'activation.log'))
    if ($Release) {
        $arguments += '-returnlicense'
    } elseif ($env:UNITY_SERIAL) {
        $arguments += @('-serial', $env:UNITY_SERIAL)
    }
    $arguments += @('-username', $env:UNITY_EMAIL, '-password', $env:UNITY_PASSWORD)
    Push-Location -LiteralPath $env:RUNNER_TEMP
    try {
        & $env:UNITY_EXE @arguments | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Unity licensing failed ($LASTEXITCODE)" }
    } finally {
        Pop-Location
    }
}

function Get-RunnerLicensingClient {
    # Only use the licensing client bundled with the pinned Editor on a disposable machine.
    # This is the native Windows Personal path used by game-ci/cli v0.1.82.
    if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:RUNNER_TEMP -or
        $env:UNITY_EXE -ne (Join-Path $env:RUNNER_TEMP 'UnityEditor/Editor/Unity.exe')) {
        throw 'Expected the temporary Editor on a disposable GitHub-hosted Windows runner'
    }
    return Join-Path (Split-Path -Parent $env:UNITY_EXE) 'Data/Resources/Licensing/Client/Unity.Licensing.Client.exe'
}

function Set-PersonalLicense([bool] $Release) {
    $client = Get-RunnerLicensingClient
    $help = & $client --help 2>&1 | Out-String
    if ($help -notmatch '--include-personal') { throw 'The pinned licensing client lacks Personal activation' }
    if ($Release) {
        $response = & $client --return-ulf 2>&1 | Out-String
        $exitCode = $LASTEXITCODE
        $missingFile = $response -match 'ULF license file not found|no ULF license'
        $returned = $response -match 'successfully returned|license (has been returned|returned successfully)'
        if (!$missingFile -and $response -notmatch 'failed to return|return failed' -and ($exitCode -eq 0 -or $returned)) {
            Write-Output 'Returned the Personal seat on this runner using ULF'
            return
        }

        # Entitlement seats may have no ULF. Only deactivate on this disposable machine.
        Write-Output "ULF return unconfirmed (client exit $exitCode, missing file: $missingFile). Trying this runner's entitlements."
        if ($help -notmatch '--deactivate-all') { throw 'The pinned client lacks entitlement deactivation.' }
        if (!$env:UNITY_EMAIL -or !$env:UNITY_PASSWORD) { throw 'Missing credentials for entitlement return.' }
        $response = & $client --deactivate-all --username $env:UNITY_EMAIL --password $env:UNITY_PASSWORD 2>&1 | Out-String
        $exitCode = $LASTEXITCODE
        if ($exitCode -ne 0 -or $response -match 'failed to deactivate|deactivation failed|authentication failed') {
            throw "Cannot confirm Personal seat return on this runner (client exit $exitCode)."
        }
        Write-Output 'Returned the Personal seat on this runner using the entitlement client'
        return
    }
    if (!$env:UNITY_EMAIL -or !$env:UNITY_PASSWORD) {
        throw 'No Unity ID configured. Add UNITY_EMAIL and UNITY_PASSWORD or select restore_only. The SDK has not run.'
    }
    # The client requires arguments. Suppress its raw output, including account details.
    $response = & $client --activate-all --include-personal --username $env:UNITY_EMAIL --password $env:UNITY_PASSWORD 2>&1 | Out-String
    if ($response -match 'No seat available|No license activation found for this computer') {
        throw 'Unity did not allocate a seat to this runner. Review available seats in Unity ID.'
    }
    if ($LASTEXITCODE -ne 0) {
        if ($response -match 'two.?factor|2fa|mfa|verification code|verify your|authenticator') {
            throw 'Unity requires interactive verification. Use an authorized interactive environment.'
        }
        throw "Personal activation was not confirmed (client exit $LASTEXITCODE)."
    }
    Write-Output 'Personal license request completed on this runner'
}

switch ($Step) {
    'mega' {
        $setup = Join-Path $env:RUNNER_TEMP 'MEGAcmdSetup64.exe'
        Get-PinnedTool 'https://mega.nz/MEGAcmdSetup64.exe' $setup '00fa8bba3078b85933f1be79f26a35b4273ad8aea71fb1cbf48a7b392b6e6895'
        $process = Start-Process -FilePath $setup -ArgumentList '/S' -WindowStyle Hidden -PassThru
        if (!$process.WaitForExit(180000) -or $process.ExitCode -ne 0) { throw 'MEGAcmd installation failed' }
        $client = Join-Path $env:LOCALAPPDATA 'MEGAcmd/MEGAclient.exe'
        if (!(Test-Path -LiteralPath $client -PathType Leaf)) { throw 'MEGAcmd client not found after setup' }
        "MEGAcmd $((Get-Item -LiteralPath $client).VersionInfo.ProductVersion)"
    }
    'vpm' {
        Write-Output 'VPM: download and verify vrc-get 1.9.3'
        $vrc = Join-Path $env:RUNNER_TEMP 'vrc-get.exe'
        Get-PinnedTool 'https://github.com/vrc-get/vrc-get/releases/download/v1.9.3/x86_64-pc-windows-msvc-vrc-get.exe' $vrc '99cb2e23ab9903ca0d31f9bb6951b50fa855555f33d80679c5a656d6b52ec7ee'
        $env:PATH = "$env:RUNNER_TEMP;$env:PATH"
        # Windows PowerShell 5.1 can turn redirected native stderr into a terminating error
        # even on exit 0. Python handles native arguments, captures both streams and checks the exit code.
        python.exe -B -X utf8 -m Tools.VpmPackages.ci
        if ($LASTEXITCODE -ne 0) { throw 'See the VPM stage and error category above.' }
    }
    'editor' { Install-Editor }
    'activate' {
        if ($env:UNITY_LICENSING_CONFIG) {
            $config = Join-Path $env:PROGRAMDATA 'Unity/config'
            New-Item -Path $config -ItemType Directory -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $config 'services-config.json') -Value $env:UNITY_LICENSING_CONFIG -Encoding utf8NoBOM
        } elseif ($env:UNITY_SERIAL) {
            if (!$env:UNITY_EMAIL -or !$env:UNITY_PASSWORD) { throw 'Incomplete serial license credentials' }
            Set-SerialLicense $false
        } else {
            Set-PersonalLicense $false
        }
    }
    'return' {
        if ($env:UNITY_LICENSING_CONFIG) { return }
        if ($env:UNITY_SERIAL) { Set-SerialLicense $true }
        else { Set-PersonalLicense $true }
        # The client can print a successful ULF return and still set a nonzero exit code.
        exit 0
    }
}
