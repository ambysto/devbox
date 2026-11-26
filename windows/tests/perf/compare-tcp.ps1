param(
    [string]$AppPath = ""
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

$portsJsonPath = Join-Path ([IO.Path]::GetTempPath()) ("devbox-compare-tcp-" + [Guid]::NewGuid().ToString('N') + ".json")

# Start a temporary local TCP listener in this process to guarantee at least one readable user TCP listener
$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$ephemeralPort = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port

try {
    $proc = Start-Process -FilePath $AppPath -ArgumentList @('--ports-json', $portsJsonPath) -PassThru -Wait
    if ($proc.ExitCode -ne 0) {
        throw "AmbystoDevBox.exe --ports-json exited with code $($proc.ExitCode)"
    }
    if (-not (Test-Path -LiteralPath $portsJsonPath)) {
        throw "ports.json was not written to $portsJsonPath"
    }

    $data = Get-Content -LiteralPath $portsJsonPath -Raw | ConvertFrom-Json
    $devBoxPorts = @{}
    foreach ($p in $data.ports) {
        $devBoxPorts["$($p.port):$($p.pid)"] = $p
    }

    # Verify our own readable user TCP listener was discovered and matches PID + port
    $selfKey = "${ephemeralPort}:$PID"
    if (-not $devBoxPorts.ContainsKey($selfKey)) {
        throw "Expected AmbystoDevBox.exe --ports-json to contain current user listener $selfKey"
    }

    # Compare against Windows Get-NetTCPConnection -State Listen for our own process and system listeners
    $osListeners = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue)
    $matchedCount = 0
    foreach ($osRow in $osListeners) {
        $key = "$($osRow.LocalPort):$($osRow.OwningProcess)"
        if ($devBoxPorts.ContainsKey($key)) {
            $matchedCount++
        }
    }

    if ($matchedCount -eq 0) {
        throw "No TCP listeners matched between AmbystoDevBox.exe and Get-NetTCPConnection -State Listen"
    }

    Write-Output "PASS: compare-tcp matched=$matchedCount devBoxTotal=$($data.ports.Count) ephemeralPort=$ephemeralPort"
    exit 0
}
finally {
    $listener.Stop()
    Remove-Item -LiteralPath $portsJsonPath -Force -ErrorAction SilentlyContinue
}
