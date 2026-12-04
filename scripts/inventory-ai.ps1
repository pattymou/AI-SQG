param([string]$EvidenceDirectory='artifacts/verification/full-flow')
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$out=[IO.Path]::GetFullPath((Join-Path $repo $EvidenceDirectory))
if(-not $out.StartsWith($repo+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Project evidence only'}
New-Item -ItemType Directory -Path $out -Force|Out-Null
$pattern='ollama|lm.?studio|vllm|llama|localai|openwebui|anythingllm|gpt4all|foundry|koboldcpp|comfyui'
$services=@(Get-Service | Where-Object {$_.Name -match $pattern -or $_.DisplayName -match $pattern} | Select-Object Name,Status)
$processes=@(Get-Process | Where-Object {$_.ProcessName -match $pattern} | Select-Object ProcessName,Id)
$ports=@(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object {$_.LocalPort -in 11434,1234,8000,8080} | Select-Object LocalAddress,LocalPort)
$variables=@(foreach($scope in @('Process','User','Machine')){
 foreach($name in [Environment]::GetEnvironmentVariables($scope).Keys){if($name -match 'OLLAMA|LMSTUDIO|LLM|MODEL_ENDPOINT|OPENAI|GEMINI|AZURE_AI|ANTHROPIC'){[pscustomobject]@{scope=$scope;name=$name}}}
})
$installed=@(foreach($key in @('HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*','HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*')){
 Get-ItemProperty $key -ErrorAction SilentlyContinue | Where-Object {$_.DisplayName -match $pattern} | Select-Object DisplayName,DisplayVersion
})
@{timeUtc=[DateTime]::UtcNow.ToString('o');services=$services;processes=$processes;localListeners=$ports;environmentVariableNamesOnly=$variables;installed=$installed;authorization='NOT VERIFIED: no approved AI-SQG service profile supplied';companyDirectory='No authorized directory/endpoint supplied; not searched';networkProbe='NOT RUN';otherProjects='Not read';credentialValues='Not read or logged'}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $out 'ai-inventory.json') -Encoding UTF8
Write-Output 'Read-only AI inventory saved; no model requests or credential values.'
