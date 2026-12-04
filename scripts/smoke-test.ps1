param(
    [string]$DotnetPath,
    [string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $repoRoot 'artifacts/tools/dotnet10/dotnet.exe'
if (-not $DotnetPath) {
    $DotnetPath = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { (Get-Command dotnet).Source }
}
$dotnetExecutable = (Resolve-Path -LiteralPath $DotnetPath).Path
$targetFramework = ([xml](Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.TargetFramework
if ($targetFramework -notmatch '^net\d+\.\d+$') { throw 'Unexpected target framework.' }
$evidencePath = if ($EvidenceDirectory) { [IO.Path]::GetFullPath($EvidenceDirectory) } else {
    Join-Path $repoRoot ('artifacts/verification/' + $targetFramework.Replace('.0', ''))
}
New-Item -ItemType Directory -Path $evidencePath -Force | Out-Null
$hostDll = Join-Path $repoRoot ('src/AI.SQG.Host/bin/Release/' + $targetFramework + '/AI.SQG.Host.dll')
if (-not (Test-Path -LiteralPath $hostDll)) { throw 'Build Release before smoke testing.' }
$probe = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 5080)
try { $probe.Start() } finally { $probe.Stop() }

function New-HostProcess([string]$environmentName) {
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $dotnetExecutable
    $startInfo.Arguments = '"' + $hostDll + '"'
    $startInfo.WorkingDirectory = $repoRoot
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = $environmentName
    $startInfo.EnvironmentVariables['DOTNET_ENVIRONMENT'] = $environmentName
    $startInfo.EnvironmentVariables['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $startInfo.EnvironmentVariables['DOTNET_ROOT'] = Split-Path -Parent $dotnetExecutable
    $startInfo.EnvironmentVariables['DOTNET_ROOT_X64'] = Split-Path -Parent $dotnetExecutable
    $startInfo.EnvironmentVariables['DOTNET_CLI_HOME'] = Join-Path $repoRoot 'artifacts/cli-home/net10'
    $startInfo.EnvironmentVariables['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'
    $startInfo.EnvironmentVariables['DOTNET_ADD_GLOBAL_TOOLS_TO_PATH'] = 'false'
    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    [void]$process.Start()
    return $process
}

$summary = @()
$developmentProcess = New-HostProcess 'Development'
try {
    $response = $null
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($developmentProcess.HasExited) { throw 'Development host exited unexpectedly.' }
        try {
            $response = Invoke-WebRequest -Uri 'http://127.0.0.1:5080/health' -UseBasicParsing -TimeoutSec 2
            break
        } catch { Start-Sleep -Milliseconds 200 }
    }
    if ($null -eq $response) { throw 'Development health endpoint did not become ready.' }
    $health = $response.Content | ConvertFrom-Json
    if ($response.StatusCode -ne 200 -or $health.service -ne 'AI-SQG' -or
        $health.status -ne 'phase1-dev' -or $health.architectureApproved -ne $false -or
        $health.ai -ne 'DEV-TEST-DOUBLE' -or $health.companyPoliciesApproved -ne $false) {
        throw 'Unexpected health response.'
    }
    $summary += 'PASS Development /health: HTTP 200, architectureApproved=false.'
    $response.Content | Set-Content -LiteralPath (Join-Path $evidencePath 'health.json') -Encoding UTF8
    try {
        Invoke-WebRequest -Uri 'http://127.0.0.1:5080/reviews' -UseBasicParsing -TimeoutSec 2 | Out-Null
        throw 'Unexpected business endpoint.'
    } catch {
        if ($null -eq $_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 404) { throw }
    }
    $summary += 'PASS /reviews: HTTP 404; no review endpoint.'
} finally {
    if (-not $developmentProcess.HasExited) { $developmentProcess.Kill(); $developmentProcess.WaitForExit() }
    $developmentProcess.StandardOutput.ReadToEnd() | Set-Content -LiteralPath (Join-Path $evidencePath 'host-development.log') -Encoding UTF8
    $developmentProcess.StandardError.ReadToEnd() | Add-Content -LiteralPath (Join-Path $evidencePath 'host-development.log') -Encoding UTF8
    $developmentProcess.Dispose()
}

$productionProcess = New-HostProcess 'Production'
try {
    if (-not $productionProcess.WaitForExit(15000)) { throw 'Production host did not reject startup.' }
    $errorText = $productionProcess.StandardError.ReadToEnd()
    $productionProcess.StandardOutput.ReadToEnd() | Set-Content -LiteralPath (Join-Path $evidencePath 'host-production.log') -Encoding UTF8
    $errorText | Add-Content -LiteralPath (Join-Path $evidencePath 'host-production.log') -Encoding UTF8
    if ($productionProcess.ExitCode -eq 0 -or $errorText -notmatch 'may only run in Development') {
        throw 'Production rejection was not the expected guard.'
    }
    $summary += 'PASS Production: nonzero exit with expected Development-only guard.'
} finally {
    if (-not $productionProcess.HasExited) { $productionProcess.Kill(); $productionProcess.WaitForExit() }
    $productionProcess.Dispose()
}
$summary | Tee-Object -FilePath (Join-Path $evidencePath 'smoke-tests.log')
