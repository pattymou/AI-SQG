param([switch]$ResumeOwnedService, [switch]$RestartOnly)
# Requires Windows UAC consent. Only manages the uniquely named AI-SQG local DEV service.
# No credentials, firewall rules, other services or existing databases are modified.
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$devRoot = Join-Path $repoRoot 'artifacts/postgres-dev'
$dataRoot = Join-Path $devRoot 'data'
$binaryRoot = Join-Path $repoRoot 'artifacts/tools/postgresql18/pgsql'
$serviceName = 'AI-SQG-PostgreSQL-18'
$statePath = Join-Path $devRoot 'service-state.json'
function Write-State([string]$state, [string]$message) {
    @{ state=$state; message=$message; service=$serviceName; port=5432; listenAddress='127.0.0.1'; requestId=$script:requestId } |
        ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
}
try {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'UAC elevation is required.' }
    foreach ($target in @($dataRoot,$binaryRoot)) {
        $resolved = [IO.Path]::GetFullPath($target)
        if (-not $resolved.StartsWith($repoRoot + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Path escaped AI-SQG.' }
        $items = @((Get-Item -LiteralPath $target -Force)) + @(Get-ChildItem -LiteralPath $target -Force -Recurse)
        if ($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) {
            throw 'Refusing recursive service ACL changes through a reparse point.'
        }
    }
    $existingService = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
    if ($existingService -and (-not $ResumeOwnedService -or $existingService.PathName -notlike ('*' + $dataRoot + '*') -or
        $existingService.PathName -notlike ('*' + $binaryRoot + '*'))) { throw 'Refusing to replace an existing service.' }
    if (-not (Test-Path -LiteralPath (Join-Path $devRoot 'initialization.json'))) { throw 'Initialization receipt is missing.' }
    $listener = Get-NetTCPConnection -State Listen -LocalPort 5432 -ErrorAction SilentlyContinue
    if ($listener) {
        $ownedPid = if (Test-Path -LiteralPath (Join-Path $dataRoot 'postmaster.pid')) { [int](Get-Content -LiteralPath (Join-Path $dataRoot 'postmaster.pid') -First 1) } else { 0 }
        if (-not $RestartOnly -or -not $existingService -or $listener.OwningProcess -ne $ownedPid -or $listener.LocalAddress -ne '127.0.0.1') { throw 'Port 5432 is occupied by an unverified process.' }
    }
    if ($RestartOnly) {
        # Regression restart needs no installer/ACL changes. UAC remains explicit.
        if (-not $existingService -or -not (Test-Path -LiteralPath (Join-Path $devRoot 'initialization.json'))) { throw 'Owned DEV service receipt missing.' }
        if ((Get-Content -LiteralPath (Join-Path $dataRoot 'PG_VERSION') -Raw).Trim() -ne '18') { throw 'Unexpected cluster version.' }
        $requestPath = Join-Path $devRoot 'restart.request'
        $deadline = [DateTime]::UtcNow.AddMinutes(10)
        while ([DateTime]::UtcNow -lt $deadline -and -not (Test-Path -LiteralPath $requestPath)) { Start-Sleep -Seconds 1 }
        if (-not (Test-Path -LiteralPath $requestPath)) { throw 'No controlled restart request.' }
        $request = Get-Content -LiteralPath $requestPath -Raw | ConvertFrom-Json
        if ($request.operation -ne 'restart-own-ai-sqg-dev' -or $request.requestId -notmatch '^[0-9a-f]{32}$') { throw 'Invalid restart request.' }
        $script:requestId = $request.requestId
        Restart-Service -Name $serviceName
        (Get-Service -Name $serviceName).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))
        Write-State 'Restarted' 'Controlled local service restart completed; no ACL or credential changes.'
        exit 0
    }
    # Stop only our verified service before changing runtime-file ACLs; PostgreSQL can
    # create owner-restricted files while running. Preserve the DPAPI client identity.
    if ($existingService -and $existingService.State -eq 'Running') {
        Stop-Service -Name $serviceName
        (Get-Service -Name $serviceName).WaitForStatus('Stopped',[TimeSpan]::FromSeconds(30))
    }
    $ownerSid = (Get-Acl -LiteralPath (Join-Path $repoRoot 'artifacts/local-secrets/postgres-dev')).Owner
    $ownerSid = ([Security.Principal.NTAccount]::new($ownerSid)).Translate([Security.Principal.SecurityIdentifier]).Value
    & takeown.exe /F $dataRoot /A /R /D Y | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot administer ACLs of this explicitly owned DEV cluster.' }
    # File ACEs must use effective rights, not directory-only inheritance flags.
    & icacls.exe $dataRoot /inheritance:r /grant:r "*$($ownerSid):F" '*S-1-5-18:F' '*S-1-5-32-544:F' '*S-1-5-20:M' /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot protect the cluster ACL.' }
    $directories = @((Get-Item -LiteralPath $dataRoot)) + @(Get-ChildItem -LiteralPath $dataRoot -Directory -Recurse)
    foreach ($directory in $directories) {
        & icacls.exe $directory.FullName /grant:r "*$($ownerSid):(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-20:(OI)(CI)M' /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Cannot set inheritable directory permissions.' }
    }
    if ((Get-Content -LiteralPath (Join-Path $dataRoot 'PG_VERSION') -Raw).Trim() -ne '18') { throw 'Unexpected cluster version.' }
    if ((Get-Content -LiteralPath (Join-Path $dataRoot 'postgresql.conf') -Raw) -notmatch "cluster_name = 'AI-SQG DEV'") { throw 'Cluster ownership marker is missing.' }
    & icacls.exe $binaryRoot /inheritance:r /grant:r "*$($ownerSid):F" '*S-1-5-18:F' '*S-1-5-32-544:F' '*S-1-5-20:RX' /T /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot grant service binary access.' }
    $binaryDirectories = @((Get-Item -LiteralPath $binaryRoot)) + @(Get-ChildItem -LiteralPath $binaryRoot -Directory -Recurse)
    foreach ($directory in $binaryDirectories) {
        & icacls.exe $directory.FullName /grant:r "*$($ownerSid):(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-20:(OI)(CI)RX' /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Cannot secure inherited service binary permissions.' }
    }
    & icacls.exe $devRoot /inheritance:r /grant:r "*$($ownerSid):(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-20:(OI)(CI)RX' /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot secure the service control directory.' }
    $pgctl = Join-Path $binaryRoot 'bin/pg_ctl.exe'
    if (-not $existingService) {
        & $pgctl register -N $serviceName -D $dataRoot -U 'NT AUTHORITY\NetworkService' -S auto -e $serviceName
        if ($LASTEXITCODE -ne 0) { throw 'Service registration failed.' }
    }
    if ((Get-Service -Name $serviceName).Status -ne 'Running') { Start-Service -Name $serviceName }
    (Get-Service -Name $serviceName).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))
    Write-State 'Running' 'Service installed as NetworkService, loopback-only, awaiting the controlled restart test.'
    $requestPath = Join-Path $devRoot 'restart.request'
    $deadline = [DateTime]::UtcNow.AddMinutes(30)
    while ([DateTime]::UtcNow -lt $deadline -and -not (Test-Path -LiteralPath $requestPath)) { Start-Sleep -Seconds 1 }
    if (Test-Path -LiteralPath $requestPath) {
        $request = Get-Content -LiteralPath $requestPath -Raw | ConvertFrom-Json
        if ($request.operation -ne 'restart-own-ai-sqg-dev' -or $request.requestId -notmatch '^[0-9a-f]{32}$') { throw 'Unexpected service operation.' }
        $script:requestId = $request.requestId
        $service = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
        if ($service.PathName -notlike ('*' + $dataRoot + '*')) { throw 'Service no longer belongs to this data directory.' }
        Restart-Service -Name $serviceName
        (Get-Service -Name $serviceName).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))
        Write-State 'Restarted' 'Controlled local service restart completed; recheck SQL connections from the validator.'
    } else {
        Write-State 'Running' 'Installed and running; restart test request was not received before the helper deadline.'
    }
} catch {
    Write-State 'Failed' $_.Exception.Message
    exit 1
}
