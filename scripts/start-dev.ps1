param([switch]$Background,[switch]$Stop,[string]$ExpectedSha)
$ErrorActionPreference='Stop'
$repoRoot=Split-Path -Parent $PSScriptRoot
$dotnet=Join-Path $repoRoot 'artifacts/tools/dotnet10/dotnet.exe'
$dll=Join-Path $repoRoot 'src/AI.SQG.Host/bin/Release/net10.0/AI.SQG.Host.dll'
if($Stop){
    $receipt=Join-Path $repoRoot 'artifacts/verification/phase1/host.pid'
    if(-not(Test-Path -LiteralPath $receipt)){throw 'No owned DEV Host PID receipt.'}
    $ownedPid=[int](Get-Content -LiteralPath $receipt -Raw)
    $owned=Get-CimInstance Win32_Process -Filter "ProcessId=$ownedPid"
    if($owned){
        if($owned.ExecutablePath -ne $dotnet -or $owned.CommandLine -notlike ('*'+$dll+'*')){throw 'PID no longer identifies this DEV Host; no process stopped.'}
        Stop-Process -Id $ownedPid
    }
    Remove-Item -LiteralPath $receipt
    Write-Output 'Owned DEV Host stopped.'
    exit 0
}
if(-not(Test-Path -LiteralPath $dll)){throw 'Run scripts/verify.ps1 first.'}
if(-not(Test-Path -LiteralPath (Join-Path $repoRoot 'artifacts/verification/phase1/migration.json'))){throw 'Run python scripts/phase1-dev.py prepare first.'}
if(Get-NetTCPConnection -LocalPort 5080 -State Listen -ErrorAction SilentlyContinue){throw 'Port 5080 is occupied; refusing to replace any service.'}
$start=[Diagnostics.ProcessStartInfo]::new()
$start.FileName=$dotnet;$start.Arguments='"'+$dll+'"';$start.WorkingDirectory=$repoRoot
$start.UseShellExecute=$false;$start.CreateNoWindow=$true
$start.EnvironmentVariables['ASPNETCORE_ENVIRONMENT']='Development'
$start.EnvironmentVariables['DOTNET_ENVIRONMENT']='Development'
$start.EnvironmentVariables['DOTNET_ROOT']=Split-Path -Parent $dotnet
$start.EnvironmentVariables['DOTNET_CLI_TELEMETRY_OPTOUT']='1'
$start.EnvironmentVariables['Logging__LogLevel__Default']='Warning'
$start.EnvironmentVariables['Logging__LogLevel__Microsoft.AspNetCore']='Warning'
$process=[Diagnostics.Process]::Start($start)
$ready=$false
for($attempt=0;$attempt -lt 40;$attempt++){
    if($process.HasExited){throw 'DEV Host exited before becoming ready; no credentials were printed.'}
    try{$health=Invoke-RestMethod -Uri 'http://127.0.0.1:5080/health' -TimeoutSec 2;if($health.status -eq 'phase1-dev'){$ready=$true;break}}catch{}
    Start-Sleep -Milliseconds 250
}
if(-not $ready){$process.Kill();throw 'Owned DEV Host did not become healthy.'}
if($ExpectedSha -and ($ExpectedSha -notmatch '^[0-9a-f]{40}$' -or $health.runtimeSha -ne $ExpectedSha)){$process.Kill();throw 'Runtime assembly SHA does not match the requested source commit.'}
if($health.workbench){
    $runtimeEvidence=Join-Path $repoRoot 'artifacts/verification/workbench'
    New-Item -ItemType Directory -Path $runtimeEvidence -Force|Out-Null
    @{runtimeSha=$health.runtimeSha;binarySha256=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.ToLower();pid=$process.Id;url='http://127.0.0.1:5080';workbench=$health.workbench;companyPoliciesApproved=$false}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $runtimeEvidence 'runtime.json') -Encoding UTF8
}
if($Background){$process.Id|Set-Content -LiteralPath (Join-Path $repoRoot 'artifacts/verification/phase1/host.pid');Write-Output ('DEV host PID '+$process.Id+'; http://127.0.0.1:5080/dev')}
else{Write-Output 'http://127.0.0.1:5080/dev';$process.WaitForExit();if($process.ExitCode -ne 0){throw 'DEV host exited with failure.'}}
