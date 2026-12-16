# Build a self-contained Windows installer; never package a failed publish.
$ErrorActionPreference = "Stop"

# Code signing. Set GREVSTATION_SIGNING_CERT_BASE64 (a base64-encoded .pfx) and
# GREVSTATION_SIGNING_CERT_PASSWORD (CI secrets of the same names) to sign Grevstation.exe, the
# installer engine and GrevstationSetup.exe. Without them the build still succeeds, unsigned, and
# Windows SmartScreen shows "unknown publisher".
# The GREVHOME_ names from before the rename to Grevstation are still accepted.
if (-not $env:GREVSTATION_SIGNING_CERT_BASE64 -and $env:GREVHOME_SIGNING_CERT_BASE64) {
    $env:GREVSTATION_SIGNING_CERT_BASE64 = $env:GREVHOME_SIGNING_CERT_BASE64
    $env:GREVSTATION_SIGNING_CERT_PASSWORD = $env:GREVHOME_SIGNING_CERT_PASSWORD
}
$script:SigningPfx = $null
if ($env:GREVSTATION_SIGNING_CERT_BASE64) {
    $script:SigningPfx = Join-Path ([System.IO.Path]::GetTempPath()) ("Grevstation-signing-" + [guid]::NewGuid().ToString("N") + ".pfx")
    [System.IO.File]::WriteAllBytes($script:SigningPfx, [Convert]::FromBase64String($env:GREVSTATION_SIGNING_CERT_BASE64))
    $script:SignTool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $script:SignTool) { $script:SignTool = (Get-Command signtool.exe -ErrorAction Stop).Source }
    Write-Host "Code signing enabled."
} else {
    Write-Host "Code signing certificate not configured; building unsigned."
}

function Invoke-CodeSign([string]$Path) {
    if (-not $script:SigningPfx) { return }
    & $script:SignTool sign /fd SHA256 /tr "http://timestamp.digicert.com" /td SHA256 /f $script:SigningPfx /p $env:GREVSTATION_SIGNING_CERT_PASSWORD /d "Grevstation" $Path
    if ($LASTEXITCODE -ne 0) { throw "Code signing failed for $Path." }
    $signature = Get-AuthenticodeSignature -FilePath $Path
    if ($signature.Status -ne "Valid") { throw "Signature check failed for ${Path}: $($signature.Status)." }
}
# Runs one installer step of the CI smoke test. A silent setup should never wait for input, but if
# one does (a hidden dialog, a stuck prerequisite) the step fails after a timeout with its log,
# instead of hanging the job until GitHub cancels it hours later.
function Invoke-SmokeStep([string]$Label, [string]$FilePath, [string[]]$Arguments, [string]$LogPath, [int]$TimeoutMinutes = 10) {
    Write-Host "Smoke test: $Label"
    $start = [System.Diagnostics.ProcessStartInfo]::new($FilePath)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $Arguments | ForEach-Object { [void]$start.ArgumentList.Add($_) }
    $process = [System.Diagnostics.Process]::Start($start)
    if (-not $process.WaitForExit($TimeoutMinutes * 60 * 1000)) {
        Write-Host "Smoke test step '$Label' did not finish within $TimeoutMinutes minutes."
        if ($LogPath -and (Test-Path $LogPath)) { Get-Content $LogPath -Tail 120 | Write-Host }
        Get-Process | Where-Object { $_.ProcessName -match 'Grevstation|unins|_iu|is-|\.tmp|WebView|EdgeUpdate|setup' } |
            Format-Table Id, ProcessName, StartTime -AutoSize | Out-String | Write-Host
        try { $process.Kill($true) } catch { }
        throw "Smoke test step '$Label' timed out."
    }
    if ($process.ExitCode -ne 0) {
        if ($LogPath -and (Test-Path $LogPath)) { Get-Content $LogPath -Tail 120 | Write-Host }
        throw "Smoke test step '$Label' failed with exit code $($process.ExitCode)."
    }
    Write-Host "Smoke test: $Label finished."
}
Push-Location (Join-Path $PSScriptRoot "..")
try {
    $publishDir = Join-Path ([System.IO.Path]::GetTempPath()) ("Grevstation-publish-" + [guid]::NewGuid().ToString("N"))
    $prerequisiteDir = Join-Path ([System.IO.Path]::GetTempPath()) ("Grevstation-prerequisites-" + [guid]::NewGuid().ToString("N"))
    $engineDir = Join-Path ([System.IO.Path]::GetTempPath()) ("Grevstation-engine-" + [guid]::NewGuid().ToString("N"))
    $launcherDir = Join-Path ([System.IO.Path]::GetTempPath()) ("Grevstation-launcher-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $prerequisiteDir | Out-Null
    New-Item -ItemType Directory -Path $engineDir | Out-Null
    New-Item -ItemType Directory -Path $launcherDir | Out-Null
    $webViewBootstrapper = Join-Path $prerequisiteDir "MicrosoftEdgeWebview2Setup.exe"

    Invoke-WebRequest -Uri "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -OutFile $webViewBootstrapper
    $webViewSignature = Get-AuthenticodeSignature -FilePath $webViewBootstrapper
    if ($webViewSignature.Status -ne "Valid" -or
        $webViewSignature.SignerCertificate.Subject -notmatch "Microsoft Corporation") {
        throw "The downloaded WebView2 prerequisite was not validly signed by Microsoft Corporation."
    }

    dotnet publish src\Grevstation\Grevstation.csproj -c Release -r win-x64 --self-contained true -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "Publish failed; installer was not built." }
    Invoke-CodeSign (Join-Path $publishDir "Grevstation.exe")

    # The Install Helper ships inside Grevstation (setup registers it once) and as its own release
    # asset, which a registered helper downloads to update itself without another UAC prompt.
    $helperDir = Join-Path $publishDir "InstallHelper"
    dotnet publish src\Grevstation.InstallHelper\Grevstation.InstallHelper.csproj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $helperDir
    if ($LASTEXITCODE -ne 0) { throw "Install Helper publish failed; installer was not built." }
    $helperExe = Join-Path $helperDir "GrevstationInstallHelper.exe"
    if (-not (Test-Path $helperExe)) { throw "Install Helper publish did not produce GrevstationInstallHelper.exe." }
    Invoke-CodeSign $helperExe
    $iscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
    if (-not (Test-Path $iscc)) { $iscc = (Get-Command ISCC.exe -ErrorAction Stop).Source }
    & $iscc "/DMyPublishDir=$publishDir" "/DMyWebViewBootstrapper=$webViewBootstrapper" "/DMyOutputDir=$engineDir" "/DMyOutputBaseFilename=GrevstationSetupEngine" installer\Grevstation.iss
    if ($LASTEXITCODE -ne 0) { throw "Installer engine compilation failed." }

    $enginePath = Join-Path $engineDir "GrevstationSetupEngine.exe"
    if (-not (Test-Path $enginePath)) { throw "Installer engine output was not created." }
    Invoke-CodeSign $enginePath

    if ($env:CI -eq "true") {
        $smokeRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("Grevstation-smoke-" + [guid]::NewGuid().ToString("N"))
        $smokeInstall = Join-Path $smokeRoot "App"
        $smokeLog = Join-Path $smokeRoot "setup.log"
        New-Item -ItemType Directory -Path $smokeRoot | Out-Null
        Invoke-SmokeStep "silent install" $enginePath @(
            "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART",
            "/DIR=$smokeInstall", "/LOG=$smokeLog", "/UPDATE=0",
            "/GAMESROOT=$(Join-Path $smokeRoot 'Games')",
            "/BIOSROOT=$(Join-Path $smokeRoot 'bios')",
            "/PCGAMES=1", "/APPS=1", "/EMULATORS=1", "/CONSOLES=PlayStation 2"
        ) $smokeLog
        if (-not (Test-Path (Join-Path $smokeInstall "Grevstation.exe"))) {
            throw "Silent installer smoke test did not install Grevstation.exe."
        }
        if (-not (Test-Path (Join-Path $smokeInstall "InstallHelper/GrevstationInstallHelper.exe"))) {
            throw "Silent installer smoke test did not install the Grevstation Install Helper."
        }
        $smokePreferences = Join-Path $smokeInstall "Data\installer-first-run.ini"
        if (-not (Test-Path $smokePreferences)) {
            throw "Silent installer smoke test did not persist first-run preferences."
        }
        $preservedPreferences = "[Setup]`r`nGamesRoot=D:\Preserve-Me`r`n"
        Set-Content -LiteralPath $smokePreferences -Value $preservedPreferences -NoNewline
        $updateLog = Join-Path $smokeRoot "update.log"
        Invoke-SmokeStep "silent update" $enginePath @(
            "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART",
            "/DIR=$smokeInstall", "/LOG=$updateLog", "/UPDATE=1",
            "/GAMESROOT=D:\Must-Not-Replace", "/BIOSROOT=D:\Must-Not-Replace"
        ) $updateLog
        if ((Get-Content -LiteralPath $smokePreferences -Raw) -ne $preservedPreferences) {
            throw "Silent update replaced the existing first-run preferences."
        }
        $smokeUninstaller = Join-Path $smokeInstall "unins000.exe"
        if (Test-Path $smokeUninstaller) {
            Invoke-SmokeStep "silent uninstall" $smokeUninstaller @(
                "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/LOG=$(Join-Path $smokeRoot 'uninstall.log')"
            ) (Join-Path $smokeRoot 'uninstall.log')
        }
    }

    dotnet publish installer\Launcher\Grevstation.Installer.csproj -c Release -r win-x64 --self-contained true -o $launcherDir "-p:EnginePath=$enginePath"
    if ($LASTEXITCODE -ne 0) { throw "Custom installer publish failed." }

    New-Item -ItemType Directory -Path dist -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $launcherDir "GrevstationSetup.exe") -Destination dist\GrevstationSetup.exe -Force
    # Signed before hashing, so the published SHA-256 (which the in-app updater checks) matches.
    Invoke-CodeSign dist\GrevstationSetup.exe
    Get-FileHash dist\GrevstationSetup.exe -Algorithm SHA256 |
        Format-List | Out-File dist\GrevstationSetup.sha256.txt
    Copy-Item -LiteralPath $helperExe -Destination dist\GrevstationInstallHelper.exe -Force
    Get-FileHash dist\GrevstationInstallHelper.exe -Algorithm SHA256 |
        Format-List | Out-File dist\GrevstationInstallHelper.sha256.txt
} finally {
    if ($publishDir -and (Test-Path $publishDir)) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
    if ($prerequisiteDir -and (Test-Path $prerequisiteDir)) { Remove-Item -LiteralPath $prerequisiteDir -Recurse -Force }
    if ($engineDir -and (Test-Path $engineDir)) { Remove-Item -LiteralPath $engineDir -Recurse -Force }
    if ($launcherDir -and (Test-Path $launcherDir)) { Remove-Item -LiteralPath $launcherDir -Recurse -Force }
    if ($script:SigningPfx -and (Test-Path $script:SigningPfx)) { Remove-Item -LiteralPath $script:SigningPfx -Force }
    if ($smokeRoot -and (Test-Path $smokeRoot)) { Remove-Item -LiteralPath $smokeRoot -Recurse -Force -ErrorAction SilentlyContinue }
    Pop-Location
}
