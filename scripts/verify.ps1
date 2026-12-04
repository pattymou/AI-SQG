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
$settings = @{
    DOTNET_ROOT = (Split-Path -Parent $dotnetExecutable)
    DOTNET_ROOT_X64 = (Split-Path -Parent $dotnetExecutable)
    DOTNET_CLI_HOME = (Join-Path $repoRoot 'artifacts/cli-home/net10')
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    DOTNET_MULTILEVEL_LOOKUP = '0'
}
$previousEnvironment = @{}
foreach ($name in $settings.Keys) {
    $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
}
Push-Location $repoRoot
try {
    $sdkVersion = & $dotnetExecutable --version
    if ($LASTEXITCODE -ne 0) { throw 'Requested SDK is unavailable. Prepare the approved SDK or pass -DotnetPath.' }
    $pinnedSdk = (Get-Content -LiteralPath global.json -Raw | ConvertFrom-Json).sdk.version
    if ($sdkVersion.Trim() -ne $pinnedSdk) { throw "Expected SDK $pinnedSdk; resolved $sdkVersion." }
    & $dotnetExecutable --info 2>&1 | Tee-Object -FilePath (Join-Path $evidencePath 'sdk-info.log')
    if ($LASTEXITCODE -ne 0) { throw 'SDK inventory failed.' }
    & $dotnetExecutable restore AI-SQG.sln --configfile NuGet.Config 2>&1 | Tee-Object -FilePath (Join-Path $evidencePath 'restore.log')
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    & $dotnetExecutable build AI-SQG.sln -c Release --no-restore 2>&1 | Tee-Object -FilePath (Join-Path $evidencePath 'build.log')
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    & $dotnetExecutable run --project tests/AI.SQG.Core.Tests -c Release --no-build 2>&1 | Tee-Object -FilePath (Join-Path $evidencePath 'core-tests.log')
    if ($LASTEXITCODE -ne 0) { throw 'Core tests failed.' }
    & $dotnetExecutable run --project tests/AI.SQG.Architecture.Tests -c Release --no-build -- $repoRoot 2>&1 | Tee-Object -FilePath (Join-Path $evidencePath 'architecture-tests.log')
    if ($LASTEXITCODE -ne 0) { throw 'Architecture tests failed.' }
}
finally {
    Pop-Location
    foreach ($name in $settings.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process')
    }
}
