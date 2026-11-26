param(
    [string]$AppPath = "",
    [string]$OutputJsonPath = ""
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
if ([string]::IsNullOrWhiteSpace($AppPath)) {
    $candidates = @(
        (Join-Path $repoRoot 'windows\src\Ambysto.DevBox.App\bin\Release\net10.0-windows10.0.26100.0\win-x64\AmbystoDevBox.exe'),
        (Join-Path $repoRoot 'windows\installer\obj\app-publish\AmbystoDevBox.exe'),
        (Join-Path $repoRoot 'windows\src\Ambysto.DevBox.App\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\AmbystoDevBox.exe')
    )
    $AppPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($AppPath)) {
        $AppPath = $candidates[0]
    }
}

if (-not (Test-Path -LiteralPath $AppPath)) {
    throw "AmbystoDevBox.exe not found at $AppPath"
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

# 1. Measure headless refresh latency (--ports-json) after one warm-up pass
$tempPortsJson = Join-Path ([IO.Path]::GetTempPath()) ("devbox-perf-ports-" + [Guid]::NewGuid().ToString('N') + ".json")
$warmupProc = Start-Process -FilePath $AppPath -ArgumentList @('--ports-json', $tempPortsJson) -PassThru -Wait
Remove-Item -LiteralPath $tempPortsJson -Force -ErrorAction SilentlyContinue
$refreshSw = [Diagnostics.Stopwatch]::StartNew()
$headlessProc = Start-Process -FilePath $AppPath -ArgumentList @('--ports-json', $tempPortsJson) -PassThru -Wait
$refreshSw.Stop()
$refreshMs = $refreshSw.ElapsedMilliseconds
Remove-Item -LiteralPath $tempPortsJson -Force -ErrorAction SilentlyContinue
if ($headlessProc.ExitCode -ne 0) {
    throw "Headless --ports-json exited with $($headlessProc.ExitCode)"
}

# 2. Measure GUI launch, Working Set, and idle CPU over a 6-second window
$suiteDir = Join-Path ([IO.Path]::GetTempPath()) ("devbox-perf-suite-" + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $suiteDir -Force)

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $AppPath
$psi.WorkingDirectory = [IO.Path]::GetDirectoryName($AppPath)
$psi.UseShellExecute = $false
$psi.Arguments = "--open ports --suite-folder `"$suiteDir`""

$sw = [Diagnostics.Stopwatch]::StartNew()
$proc = [Diagnostics.Process]::Start($psi)

try {
    $launchMs = $null
    while ($sw.ElapsedMilliseconds -lt 15000) {
        if ($proc.HasExited) {
            throw "AmbystoDevBox.exe exited early with code $($proc.ExitCode)"
        }

        $win = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [System.Windows.Automation.TreeScope]::Children,
            (New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)),
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Ambysto DevBox')))))

        if ($null -ne $win) {
            $title = $win.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'PortsTitleText')))
            if ($null -ne $title -and -not $title.Current.IsOffscreen) {
                $launchMs = $sw.ElapsedMilliseconds
                break
            }
        }

        Start-Sleep -Milliseconds 25
    }

    if ($null -eq $launchMs) {
        throw "MainWindow did not become ready within 15,000 ms"
    }

    Start-Sleep -Milliseconds 1000
    $proc.Refresh()
    $cpuStart = $proc.TotalProcessorTime
    $wallStart = [Diagnostics.Stopwatch]::StartNew()
    $logicalCores = [Environment]::ProcessorCount

    Start-Sleep -Seconds 6
    $proc.Refresh()
    $wallSeconds = $wallStart.Elapsed.TotalSeconds
    $cpuDeltaSeconds = ($proc.TotalProcessorTime - $cpuStart).TotalSeconds
    $idleCpuPercent = [Math]::Round(($cpuDeltaSeconds / ($wallSeconds * $logicalCores)) * 100.0, 2)
    $workingSetBytes = $proc.WorkingSet64
    $workingSetMiB = [Math]::Round($workingSetBytes / 1MB, 2)

    $result = [ordered]@{
        timestampUtc = [DateTime]::UtcNow.ToString('o')
        appPath = $AppPath
        refreshMilliseconds = $refreshMs
        launchMilliseconds = $launchMs
        workingSetBytes = $workingSetBytes
        workingSetMiB = $workingSetMiB
        idleCpuPercent = $idleCpuPercent
        logicalCores = $logicalCores
    }

    if (-not [string]::IsNullOrWhiteSpace($OutputJsonPath)) {
        $outDir = [IO.Path]::GetDirectoryName($OutputJsonPath)
        if (-not [string]::IsNullOrEmpty($outDir)) {
            [void](New-Item -ItemType Directory -Path $outDir -Force)
        }
        ($result | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath $OutputJsonPath -Encoding UTF8
    }

    Write-Output ("PASS: perf-check refreshMs=$refreshMs launchMs=$launchMs workingSetMiB=$workingSetMiB idleCpuPercent=$idleCpuPercent%")
    exit 0
}
finally {
    if (-not $proc.HasExited) {
        [void]$proc.CloseMainWindow()
        if (-not $proc.WaitForExit(5000)) {
            $proc.Kill()
            [void]$proc.WaitForExit(3000)
        }
    }
    $proc.Dispose()
    Remove-Item -LiteralPath $suiteDir -Recurse -Force -ErrorAction SilentlyContinue
}
