# Persistent supervised runner for AI-SQG DEV Host (Windows Task Scheduler AtStartup).
# Keeps loopback-only 127.0.0.1:5080, logs to artifacts/logs/dev-host*.log, waits for PostgreSQL,
# and auto-restarts on unexpected exit. No credentials are read, stored, or printed by this script.
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $repoRoot 'artifacts/tools/dotnet10/dotnet.exe'
$dll = Join-Path $repoRoot 'src/AI.SQG.Host/bin/Release/net10.0/AI.SQG.Host.dll'
$logDir = Join-Path $repoRoot 'artifacts/logs'
$logFile = Join-Path $logDir 'dev-host.log'
$stdoutFile = Join-Path $logDir 'dev-host.stdout.log'
$stderrFile = Join-Path $logDir 'dev-host.stderr.log'
$pidFile = Join-Path $repoRoot 'artifacts/verification/phase1/host.pid'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path -Parent $pidFile) -Force | Out-Null

function Write-SvcLog([string]$msg) {
    $ts = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    Add-Content -LiteralPath $logFile -Value "[$ts] $msg" -Encoding UTF8
}

function Rotate-LogIfLarge([string]$path) {
    if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path).Length -gt 10MB)) {
        $bak = "$path.1"
        Move-Item -LiteralPath $path -Destination $bak -Force
    }
}

function Archive-PreviousStreamLog([string]$src, [string]$label) {
    if ((Test-Path -LiteralPath $src) -and ((Get-Item -LiteralPath $src).Length -gt 0)) {
        Write-SvcLog "--- Previous $label ---"
        Get-Content -LiteralPath $src -Tail 200 -ErrorAction SilentlyContinue | Add-Content -LiteralPath $logFile -Encoding UTF8
    }
}

function Test-LocalTcpPort([int]$port) {
    $tcp = New-Object System.Net.Sockets.TcpClient
    try {
        $iar = $tcp.BeginConnect('127.0.0.1', $port, $null, $null)
        if ($iar.AsyncWaitHandle.WaitOne(1000, $false) -and $tcp.Connected) {
            $tcp.EndConnect($iar)
            return $true
        }
    } catch {
    } finally {
        $tcp.Close()
    }
    return $false
}

function Wait-LocalPostgres([int]$timeoutSeconds = 60) {
    $deadline = (Get-Date).AddSeconds($timeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (Test-LocalTcpPort 5432) { return $true }
        Start-Sleep -Seconds 2
    }
    return $false
}

Write-SvcLog "Supervisor starting under user $env:USERDOMAIN\$env:USERNAME (PID=$PID)."
if (-not (Test-Path -LiteralPath $dotnet) -or -not (Test-Path -LiteralPath $dll)) {
    Write-SvcLog "ERROR: Missing dotnet10 or Release AI.SQG.Host.dll."
    exit 1
}

function Wait-LanListenIp([int]$timeoutSeconds = 30) {
    $cfgPath = Join-Path $repoRoot 'artifacts/local-secrets/lan-entry.dev.json'
    if (-not (Test-Path -LiteralPath $cfgPath)) { return $null }
    try {
        $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $lip = $cfg.listenIp
        if ([string]::IsNullOrWhiteSpace($lip)) { return $null }
        $deadline = (Get-Date).AddSeconds($timeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            $ips = [System.Net.Dns]::GetHostAddresses([System.Net.Dns]::GetHostName()) | ForEach-Object { $_.IPAddressToString }
            if ($ips -contains $lip) { return $lip }
            Start-Sleep -Seconds 2
        }
        Write-SvcLog "WARN: Configured LAN listenIp $lip not yet assigned within ${timeoutSeconds}s; continuing."
        return $lip
    } catch { return $null }
}

$lanIpReady = Wait-LanListenIp 30
if ($lanIpReady) { Write-SvcLog "OK: LAN listenIp $lanIpReady is active." }

if (-not (Wait-LocalPostgres 60)) {
    Write-SvcLog "WARN: PostgreSQL 127.0.0.1:5432 did not respond within 60s; continuing startup."
} else {
    Write-SvcLog "OK: Local PostgreSQL 127.0.0.1:5432 is listening."
}

$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DOTNET_ENVIRONMENT = 'Development'
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:Logging__LogLevel__Default = 'Warning'
[Environment]::SetEnvironmentVariable('Logging__LogLevel__Microsoft.AspNetCore', 'Warning', 'Process')

while ($true) {
    try {
        Rotate-LogIfLarge $logFile
        if (Test-LocalTcpPort 5080) {
            Write-SvcLog "Port 127.0.0.1:5080 is already listening; waiting 10s."
            Start-Sleep -Seconds 10
            continue
        }

        Archive-PreviousStreamLog $stdoutFile 'stdout'
        Archive-PreviousStreamLog $stderrFile 'stderr'

        $proc = Start-Process -FilePath $dotnet `
            -ArgumentList @('"' + $dll + '"') `
            -WorkingDirectory $repoRoot `
            -WindowStyle Hidden `
            -PassThru `
            -RedirectStandardOutput $stdoutFile `
            -RedirectStandardError $stderrFile

        $proc.Id | Set-Content -LiteralPath $pidFile -Encoding UTF8
        Write-SvcLog "Started AI.SQG.Host PID=$($proc.Id) on http://127.0.0.1:5080."
        $proc.WaitForExit()
        $exitCode = $proc.ExitCode
        Write-SvcLog "AI.SQG.Host PID=$($proc.Id) exited with code $exitCode; restarting in 5s."
    } catch {
        Write-SvcLog "ERROR in supervisor loop: $($_.Exception.Message)"
    }
    Start-Sleep -Seconds 5
}