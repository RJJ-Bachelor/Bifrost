param(
    [string]$FrontendUrl = 'http://localhost:7000',
    [int]$StartupTimeoutSeconds = 180,
    [string]$DashboardUrl = 'http://localhost:15199'
)

$ErrorActionPreference = 'Stop'
$script:DemoUrlErrors = @{}

function Find-DemoBrowser {
    param([string]$Executable, [string]$RelativePath)

    foreach ($installRoot in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:LOCALAPPDATA)) {
        if ($installRoot) {
            $candidate = Join-Path $installRoot $RelativePath
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                return $candidate
            }
        }
    }

    $command = Get-Command $Executable -CommandType Application -ErrorAction SilentlyContinue
    if ($command) {
        return ($command | Select-Object -First 1).Source
    }
}

function Test-DemoUrl {
    param([string]$Url)

    try {
        $null = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 10
        $script:DemoUrlErrors.Remove($Url)
        return $true
    }
    catch {
        $script:DemoUrlErrors[$Url] = $_.Exception.Message
        return $false
    }
}

function Open-DemoWindow {
    param([string]$BrowserPath, [string[]]$BrowserArguments)

    try {
        Start-Process -FilePath $BrowserPath -ArgumentList $BrowserArguments
    }
    catch {
        Write-Warning "Could not open ${BrowserPath}: $($_.Exception.Message)"
    }
}

function Open-DemoFrontendWindows {
    param([object[]]$Browsers, [string]$Url)

    foreach ($browser in $Browsers) {
        Open-DemoWindow $browser.Path @('--new-window', $Url)
        Open-DemoWindow $browser.Path @($browser.PrivateArgument, '--new-window', $Url)
    }
}

$browsers = @(
    @{
        Name = 'Chrome'
        Path = Find-DemoBrowser 'chrome.exe' 'Google\Chrome\Application\chrome.exe'
        PrivateArgument = '--incognito'
    },
    @{
        Name = 'Edge'
        Path = Find-DemoBrowser 'msedge.exe' 'Microsoft\Edge\Application\msedge.exe'
        PrivateArgument = '--inprivate'
    }
)

foreach ($browser in $browsers) {
    if (-not $browser.Path) {
        Write-Warning "$($browser.Name) was not found. Its demo windows will not be opened."
    }
}

$browsers = @($browsers | Where-Object { $_.Path })
if ($browsers.Count -eq 0) {
    exit 1
}

Write-Host "Waiting for the demo dashboard at $DashboardUrl ..."
$deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
$chrome = $browsers | Where-Object { $_.Name -eq 'Chrome' } | Select-Object -First 1
$dashboardReady = $false

while ((Get-Date) -lt $deadline) {
    if (Test-DemoUrl $DashboardUrl) {
        $dashboardReady = $true
        break
    }

    Start-Sleep -Seconds 1
}

if (-not $dashboardReady) {
    Write-Warning "The demo dashboard did not become ready within $StartupTimeoutSeconds seconds. Last check: $($script:DemoUrlErrors[$DashboardUrl])"
    Write-Warning 'Opening the demo windows anyway. Refresh the pages when the application is ready.'
}

if ($chrome) {
    Open-DemoWindow $chrome.Path @('--new-window', $DashboardUrl)
}

# Launch the frontend in the browsers without a separate PowerShell readiness check.
Open-DemoFrontendWindows $browsers $FrontendUrl

if (-not $dashboardReady) {
    exit 1
}
