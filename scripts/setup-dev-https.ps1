<#
.SYNOPSIS
Creates an isolated AI-SQG DEV Local Root CA and a browser-compliant 365-day SAN leaf TLS certificate
for the configured local LAN IP (plus 127.0.0.1 and localhost), stores the leaf PFX password encrypted via CurrentUser DPAPI,
installs the public Root CA on this DEV host, and creates a source-IP-restricted inbound firewall rule for TCP 5443.
Zero plaintext secrets are printed or logged.
#>
$ErrorActionPreference = 'Stop'
$lanCfgFile = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\local-secrets\lan-entry.dev.json'
$devHostIp = if (Test-Path $lanCfgFile) { (Get-Content $lanCfgFile -Raw | ConvertFrom-Json).listenIp } else { '127.0.0.1' }
if ([string]::IsNullOrWhiteSpace($devHostIp)) { $devHostIp = '127.0.0.1' }
$root = 'D:\AI-SQG'
$httpsDir = Join-Path $root 'artifacts\local-secrets\https-dev'
$lanPath = Join-Path $root 'artifacts\local-secrets\lan-entry.dev.json'
New-Item -ItemType Directory -Force -Path $httpsDir | Out-Null

$rootCerPath = Join-Path $httpsDir 'ai-sqg-dev-root-ca.cer'
$leafPfxPath = Join-Path $httpsDir 'ai-sqg-dev-https.pfx'
$pwdDpapiPath = Join-Path $httpsDir 'ai-sqg-dev-https-pwd.dpapi'

Add-Type -AssemblyName System.Security

if (-not (Test-Path $leafPfxPath) -or -not (Test-Path $pwdDpapiPath) -or -not (Test-Path $rootCerPath)) {
    # 1. Create DEV Local Root CA (3072-bit RSA, SHA-256, 5 years, CA:TRUE, pathlen:0)
    $ca = New-SelfSignedCertificate `
        -Subject 'CN=AI-SQG DEV Local Root CA, O=AI-SQG DEV Isolated' `
        -KeyAlgorithm RSA `
        -KeyLength 3072 `
        -HashAlgorithm SHA256 `
        -KeyExportPolicy NonExportable `
        -KeyUsage CertSign, CRLSign `
        -TextExtension @('2.5.29.19={critical}{text}ca=1&pathlength=0') `
        -NotBefore (Get-Date).AddMinutes(-5) `
        -NotAfter (Get-Date).AddYears(5) `
        -CertStoreLocation 'Cert:\CurrentUser\My'

    # Export public Root CA .cer ONLY (no private key)
    Export-Certificate -Cert $ca -FilePath $rootCerPath -Force | Out-Null

    # Install public Root CA on this DEV host so local Chrome/Kestrel validate strictly without disabling TLS checks
    Import-Certificate -FilePath $rootCerPath -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null

    # 2. Create 365-day Server Leaf Cert signed by the DEV Root CA with strict SAN (IP + loopback + localhost) & ServerAuth EKU
    $leaf = New-SelfSignedCertificate `
        -Subject "CN=$devHostIp" `
        -Signer $ca `
        -KeyAlgorithm RSA `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -KeyExportPolicy Exportable `
        -KeyUsage DigitalSignature, KeyEncipherment `
        -TextExtension @(
            '2.5.29.19={critical}{text}ca=0',
            '2.5.29.37={text}1.3.6.1.5.5.7.3.1',
            "2.5.29.17={text}ipaddress=$devHostIp&ipaddress=127.0.0.1&dns=localhost"
        ) `
        -NotBefore (Get-Date).AddMinutes(-5) `
        -NotAfter (Get-Date).AddDays(365) `
        -CertStoreLocation 'Cert:\CurrentUser\My'

    # Generate strong random PFX password and protect with CurrentUser DPAPI
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $bytes = New-Object byte[] 36
    $rng.GetBytes($bytes)
    $rng.Dispose()
    $plainPwd = [Convert]::ToBase64String($bytes)
    $secPwd = ConvertTo-SecureString -String $plainPwd -Force -AsPlainText

    Export-PfxCertificate -Cert $leaf -FilePath $leafPfxPath -Password $secPwd -ChainOption BuildChain -Force | Out-Null
    $protectedBytes = [System.Security.Cryptography.ProtectedData]::Protect(
        [Text.Encoding]::UTF8.GetBytes($plainPwd),
        $null,
        [System.Security.Cryptography.DataProtectionScope]::CurrentUser
    )
    [IO.File]::WriteAllBytes($pwdDpapiPath, $protectedBytes)

    # Remove ephemeral cert objects from CurrentUser\My (CA private key discarded so it cannot be reused; leaf loaded from DPAPI-protected PFX)
    Remove-Item -Path ("Cert:\CurrentUser\My\" + $leaf.Thumbprint) -Force
    Remove-Item -Path ("Cert:\CurrentUser\My\" + $ca.Thumbprint) -Force
    Write-Output ("CERT_CREATED_OK CA_THUMB=" + $ca.Thumbprint + " LEAF_THUMB=" + $leaf.Thumbprint)
} else {
    Write-Output "CERT_ALREADY_EXISTS_OK"
}

# 3. Verify strict chain trust of exported PFX on this host
$pwdBytes = [System.Security.Cryptography.ProtectedData]::Unprotect(
    [IO.File]::ReadAllBytes($pwdDpapiPath),
    $null,
    [System.Security.Cryptography.DataProtectionScope]::CurrentUser
)
$checkPwd = [Text.Encoding]::UTF8.GetString($pwdBytes)
$x509 = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($leafPfxPath, $checkPwd)
$chain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
$chain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
$chainOk = $chain.Build($x509)
$sanExt = ($x509.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' }).Format($false)
Write-Output ("VERIFY_CHAIN_OK=" + $chainOk + " SUBJECT=" + $x509.Subject + " NOT_AFTER=" + $x509.NotAfter.ToString('yyyy-MM-dd') + " SAN=" + $sanExt)
if (-not $chainOk) { throw "Certificate chain verification failed on DEV host!" }

# 4. Update lan-entry.dev.json with httpsPort=5443 & cert paths (preserving existing allowlist)
$lan = Get-Content -Raw -Encoding UTF8 $lanPath | ConvertFrom-Json
$lan | Add-Member -NotePropertyName 'httpsPort' -NotePropertyValue 5443 -Force
$lan | Add-Member -NotePropertyName 'httpsCertPath' -NotePropertyValue 'artifacts/local-secrets/https-dev/ai-sqg-dev-https.pfx' -Force
$lan | Add-Member -NotePropertyName 'httpsPwdDpapiPath' -NotePropertyValue 'artifacts/local-secrets/https-dev/ai-sqg-dev-https-pwd.dpapi' -Force
($lan | ConvertTo-Json -Depth 5) | Set-Content -Path $lanPath -Encoding UTF8

# 5. Create strict source-IP-allowlisted Windows Firewall rule for TCP 5443 (matching TCP 5080 rule)
$ruleName = 'AI-SQG DEV Host HTTPS (Owner LAN Allowlist)'
$allowedIps = @($lan.allowedClientIps)
if (-not (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule `
        -DisplayName $ruleName `
        -Direction Inbound `
        -Action Allow `
        -Protocol TCP `
        -LocalPort 5443 `
        -RemoteAddress $allowedIps `
        -Profile Any | Out-Null
    Write-Output ("FIREWALL_CREATED_OK PORT=5443 REMOTE=" + ($allowedIps -join ','))
} else {
    Write-Output "FIREWALL_ALREADY_EXISTS_OK"
}
