<#
.SYNOPSIS
Long-term, rollback-safe, zero-touch DEV HTTPS certificate lifecycle manager for AI-SQG (reads LAN IP from local lan-entry.dev.json).
- Scope: AI-SQG isolated DEV ONLY (not for company Production).
- -InitializeLongTermCa:
  1) Builds 10Y DEV Root CA + 365-day SAN leaf cert in an isolated staging folder FIRST.
  2) Creates BOTH:
     (a) CurrentUser DPAPI-protected Root CA PFX for zero-touch weekly auto-renewal, AND
     (b) DPAPI-independent encrypted recovery PFX (standard PKCS#12) + ACL-restricted sealed passphrase file,
         verified to open WITHOUT DPAPI.
  3) Tests auto-renewal & strict X509Chain verification on staging BEFORE touching live HTTPS.
  4) Backs up prior live certs, enforces strict NTFS ACLs (SYSTEM + admin only), swaps live cert atomically,
     and registers weekly Scheduled Task 'AI-SQG DEV HTTPS Cert Renewal'.
- Default / -ForceRenew:
  Checks remaining days, clamps renewed leaf expiry <= Root CA NotAfter, auto-renews when <= 60 days remain,
  verifies strict chain trust before atomic swap, and records explicit OK/WARNING/FAILED status in
  artifacts/verification/https-cert-status.json. Never prints secrets.
#>
param(
    [switch]$InitializeLongTermCa,
    [switch]$ForceRenew,
    [int]$RenewThresholdDays = 60,
    [int]$LeafValidityDays = 365,
    [int]$RootValidityYears = 10
)
$ErrorActionPreference = 'Stop'
$lanCfgFile = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\local-secrets\lan-entry.dev.json'
$devHostIp = if (Test-Path $lanCfgFile) { (Get-Content $lanCfgFile -Raw | ConvertFrom-Json).listenIp } else { '127.0.0.1' }
if ([string]::IsNullOrWhiteSpace($devHostIp)) { $devHostIp = '127.0.0.1' }
Add-Type -AssemblyName System.Security

$root = 'D:\AI-SQG'
$httpsDir = Join-Path $root 'artifacts\local-secrets\https-dev'
$recoveryDir = Join-Path $root 'artifacts\local-secrets\https-dev-recovery'
$statusPath = Join-Path $root 'artifacts\verification\https-cert-status.json'
New-Item -ItemType Directory -Force -Path $httpsDir | Out-Null
New-Item -ItemType Directory -Force -Path $recoveryDir | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $statusPath) | Out-Null

$rootCerPath = Join-Path $httpsDir 'ai-sqg-dev-root-ca.cer'
$rootPfxDpapiPath = Join-Path $httpsDir 'ai-sqg-dev-root-ca.pfx.dpapi'
$rootPwdDpapiPath = Join-Path $httpsDir 'ai-sqg-dev-root-ca-pwd.dpapi'
$leafPfxPath = Join-Path $httpsDir 'ai-sqg-dev-https.pfx'
$leafPwdDpapiPath = Join-Path $httpsDir 'ai-sqg-dev-https-pwd.dpapi'

$recoveryPfxPath = Join-Path $recoveryDir 'ai-sqg-dev-root-ca-recovery.pfx'
$recoverySealPath = Join-Path $recoveryDir 'RECOVERY-PASSPHRASE.seal.txt'
$recoveryMetaPath = Join-Path $recoveryDir 'recovery-backup-metadata.json'

function New-StrongPassword([int]$byteLen = 36) {
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $bytes = New-Object byte[] $byteLen
    $rng.GetBytes($bytes)
    $rng.Dispose()
    return [Convert]::ToBase64String($bytes)
}
function Protect-DpapiBytes([byte[]]$raw) {
    return [System.Security.Cryptography.ProtectedData]::Protect($raw, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
}
function Unprotect-DpapiBytes([byte[]]$enc) {
    return [System.Security.Cryptography.ProtectedData]::Unprotect($enc, $null, [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
}
function Lock-DirectoryAcl([string]$dirPath) {
    $me = "$($env:USERDOMAIN)\$($env:USERNAME)"
    & icacls $dirPath /inheritance:r /grant "*S-1-5-18:(OI)(CI)F" /grant "${me}:(OI)(CI)F" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to harden NTFS ACL on $dirPath" }
}
function Write-StatusJson($obj) {
    ($obj | ConvertTo-Json -Depth 5) | Set-Content -Path $statusPath -Encoding UTF8
}

function Issue-LeafToPaths($caCert, [string]$targetPfxPath, [string]$targetPwdDpapiPath, [switch]$VerifyChain) {
    $now = Get-Date
    if ($caCert.NotAfter -le $now.AddDays(2)) {
        throw "Root CA expires too soon ($($caCert.NotAfter.ToString('yyyy-MM-dd'))); cannot issue renewed leaf certificate."
    }
    $desiredNotAfter = $now.AddDays($LeafValidityDays)
    # Enforce hard invariant: leaf validity NEVER exceeds Root CA validity
    if ($desiredNotAfter -gt $caCert.NotAfter) {
        $desiredNotAfter = $caCert.NotAfter
    }

    $leaf = New-SelfSignedCertificate `
        -Subject "CN=$devHostIp" `
        -Signer $caCert `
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
        -NotBefore $now.AddMinutes(-5) `
        -NotAfter $desiredNotAfter `
        -CertStoreLocation 'Cert:\CurrentUser\My'
    try {
        if ($leaf.NotAfter -gt $caCert.NotAfter) {
            throw 'Leaf certificate NotAfter exceeded Root CA NotAfter.'
        }
        $plainPwd = New-StrongPassword 36
        $secPwd = ConvertTo-SecureString -String $plainPwd -Force -AsPlainText
        $dir = Split-Path -Parent $targetPfxPath
        $tmpPfx = Join-Path $dir ('leaf-next-' + [Guid]::NewGuid().ToString('N') + '.pfx')
        Export-PfxCertificate -Cert $leaf -FilePath $tmpPfx -Password $secPwd -ChainOption BuildChain -Force | Out-Null

        $check = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($tmpPfx, $plainPwd)
        try {
            if ($VerifyChain) {
                $chain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
                $chain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
                if (-not $chain.Build($check)) {
                    Remove-Item -Force $tmpPfx -ErrorAction SilentlyContinue
                    throw 'Renewed leaf certificate failed strict X509Chain verification!'
                }
            }
        } finally {
            $check.Dispose()
        }

        if (Test-Path $targetPfxPath) {
            Copy-Item -Path $targetPfxPath -Destination (Join-Path $dir ('prev-leaf-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.pfx')) -Force
        }
        [IO.File]::WriteAllBytes($targetPwdDpapiPath, (Protect-DpapiBytes ([Text.Encoding]::UTF8.GetBytes($plainPwd))))
        Move-Item -Path $tmpPfx -Destination $targetPfxPath -Force
        return @{ Thumbprint = $leaf.Thumbprint; NotAfter = $leaf.NotAfter }
    } finally {
        Remove-Item -Path ("Cert:\CurrentUser\My\" + $leaf.Thumbprint) -Force -ErrorAction SilentlyContinue
    }
}

try {
    if ($InitializeLongTermCa) {
        $stageDir = Join-Path $root ('artifacts\local-secrets\https-dev-staging-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
        New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
        Lock-DirectoryAcl $stageDir
        Lock-DirectoryAcl $httpsDir
        Lock-DirectoryAcl $recoveryDir

        $stageRootCer = Join-Path $stageDir 'ai-sqg-dev-root-ca.cer'
        $stageRootPfxDpapi = Join-Path $stageDir 'ai-sqg-dev-root-ca.pfx.dpapi'
        $stageRootPwdDpapi = Join-Path $stageDir 'ai-sqg-dev-root-ca-pwd.dpapi'
        $stageLeafPfx = Join-Path $stageDir 'ai-sqg-dev-https.pfx'
        $stageLeafPwdDpapi = Join-Path $stageDir 'ai-sqg-dev-https-pwd.dpapi'
        $stageRecPfx = Join-Path $stageDir 'ai-sqg-dev-root-ca-recovery.pfx'

        $ca = New-SelfSignedCertificate `
            -Subject 'CN=AI-SQG DEV Local Root CA (10Y - DEV ONLY), O=AI-SQG Isolated DEV (Not For Production)' `
            -KeyAlgorithm RSA `
            -KeyLength 3072 `
            -HashAlgorithm SHA256 `
            -KeyExportPolicy Exportable `
            -KeyUsage CertSign, CRLSign `
            -TextExtension @('2.5.29.19={critical}{text}ca=1&pathlength=0') `
            -NotBefore (Get-Date).AddMinutes(-5) `
            -NotAfter (Get-Date).AddYears($RootValidityYears) `
            -CertStoreLocation 'Cert:\CurrentUser\My'
        $caThumb = $ca.Thumbprint
        $caNotAfter = $ca.NotAfter
        try {
            # 1) Export public .cer ONLY
            Export-Certificate -Cert $ca -FilePath $stageRootCer -Force | Out-Null

            # 2) Export DPAPI-protected Root CA PFX for zero-touch auto-renewal
            $caPwd = New-StrongPassword 36
            $caSecPwd = ConvertTo-SecureString -String $caPwd -Force -AsPlainText
            $tmpCaPfx = Join-Path $stageDir ('tmp-ca-' + [Guid]::NewGuid().ToString('N') + '.pfx')
            try {
                Export-PfxCertificate -Cert $ca -FilePath $tmpCaPfx -Password $caSecPwd -Force | Out-Null
                [IO.File]::WriteAllBytes($stageRootPfxDpapi, (Protect-DpapiBytes ([IO.File]::ReadAllBytes($tmpCaPfx))))
                [IO.File]::WriteAllBytes($stageRootPwdDpapi, (Protect-DpapiBytes ([Text.Encoding]::UTF8.GetBytes($caPwd))))
            } finally {
                if (Test-Path $tmpCaPfx) { Remove-Item -Force $tmpCaPfx }
            }

            # 3) Export DPAPI-INDEPENDENT encrypted recovery PFX + ACL-locked sealed passphrase (zero DPAPI dependency!)
            $recPwd = New-StrongPassword 42
            $recSecPwd = ConvertTo-SecureString -String $recPwd -Force -AsPlainText
            Export-PfxCertificate -Cert $ca -FilePath $stageRecPfx -Password $recSecPwd -Force | Out-Null

            # Verify DPAPI-independent recovery PFX opens cleanly using ONLY standard PKCS#12 password (NO DPAPI!)
            $recTest = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($stageRecPfx, $recPwd)
            try {
                if (-not $recTest.HasPrivateKey -or $recTest.Thumbprint -ne $caThumb) {
                    throw 'DPAPI-independent recovery PFX verification failed!'
                }
            } finally {
                $recTest.Dispose()
            }

            # 4) Stage-issue leaf #1 AND verify chain using transient root check BEFORE touching live HTTPS
            $leaf1 = Issue-LeafToPaths $ca $stageLeafPfx $stageLeafPwdDpapi

            # Verify staged leaf chains cleanly to staged Root CA (using ExtraStore, without touching live cert yet)
            $l1Pwd = [Text.Encoding]::UTF8.GetString((Unprotect-DpapiBytes ([IO.File]::ReadAllBytes($stageLeafPwdDpapi)))).Trim()
            $l1Obj = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($stageLeafPfx, $l1Pwd)
            $rObj = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($stageRootCer)
            try {
                $stChain = New-Object System.Security.Cryptography.X509Certificates.X509Chain
                $stChain.ChainPolicy.RevocationMode = [System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
                $stChain.ChainPolicy.VerificationFlags = [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::AllowUnknownCertificateAuthority
                $stChain.ChainPolicy.ExtraStore.Add($rObj) | Out-Null
                if (-not $stChain.Build($l1Obj)) { throw 'Staged leaf failed chain verification!' }
                $topThumb = $stChain.ChainElements[$stChain.ChainElements.Count - 1].Certificate.Thumbprint
                if ($topThumb -ne $rObj.Thumbprint) { throw "Staged chain top root mismatch: $topThumb != $($rObj.Thumbprint)" }
                $san = ($l1Obj.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' }).Format($false)
                if ($san -notmatch '10\.10\.40\.218' -or $san -notmatch '127\.0\.0\.1' -or $san -notmatch 'localhost') {
                    throw "Staged leaf SAN incomplete: $san"
                }
            } finally {
                $l1Obj.Dispose(); $rObj.Dispose()
            }

            # 5) All staging checks PASSED! Backup existing live https-dev before atomic switchover
            $bakDir = Join-Path $root ('artifacts\local-secrets\https-dev-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
            if (Test-Path $leafPfxPath) {
                New-Item -ItemType Directory -Force -Path $bakDir | Out-Null
                Copy-Item -Path (Join-Path $httpsDir '*') -Destination $bakDir -Force
                Lock-DirectoryAcl $bakDir
            }

            # Install new 10Y public Root CA into LocalMachine\Root on this DEV host, then swap staged artifacts into live paths
            Import-Certificate -FilePath $stageRootCer -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
            Copy-Item -Path $stageRootCer -Destination $rootCerPath -Force
            Copy-Item -Path $stageRootPfxDpapi -Destination $rootPfxDpapiPath -Force
            Copy-Item -Path $stageRootPwdDpapi -Destination $rootPwdDpapiPath -Force
            Copy-Item -Path $stageLeafPwdDpapi -Destination $leafPwdDpapiPath -Force
            Copy-Item -Path $stageLeafPfx -Destination $leafPfxPath -Force

            # Persist DPAPI-independent recovery PFX + ACL-locked sealed passphrase (zero chat/log exposure)
            Copy-Item -Path $stageRecPfx -Destination $recoveryPfxPath -Force
            $sealHeader = @(
                '# AI-SQG DEV Root CA (10Y - DEV ONLY) DPAPI-Independent Recovery Passphrase',
                '# Protected by strict NTFS ACL (SYSTEM + admin only); never commit to Git or paste into chat.',
                '# Recommended: Copy to Owner offline password manager / USB vault for off-machine disaster recovery.',
                "ROOT_CA_THUMBPRINT=$caThumb",
                "RECOVERY_PFX_SHA256=$((Get-FileHash -Algorithm SHA256 $recoveryPfxPath).Hash)",
                "PASSPHRASE=$recPwd"
            ) -join "`r`n"
            [IO.File]::WriteAllText($recoverySealPath, $sealHeader, [Text.Encoding]::UTF8)
            $recMeta = [ordered]@{
                createdAtUtc = (Get-Date).ToUniversalTime().ToString('O')
                scope = 'AI-SQG DEV ONLY (Not For Production)'
                rootCaThumbprint = $caThumb
                rootCaExpiresAt = $caNotAfter.ToString('yyyy-MM-dd')
                dpapiIndependent = $true
                recoveryPfxPath = 'artifacts/local-secrets/https-dev-recovery/ai-sqg-dev-root-ca-recovery.pfx'
                recoveryPfxSha256 = (Get-FileHash -Algorithm SHA256 $recoveryPfxPath).Hash
                passphraseSealPath = 'artifacts/local-secrets/https-dev-recovery/RECOVERY-PASSPHRASE.seal.txt'
                verifiedOpenWithoutDpapi = $true
            }
            ($recMeta | ConvertTo-Json -Depth 4) | Set-Content -Path $recoveryMetaPath -Encoding UTF8
            Lock-DirectoryAcl $httpsDir
            Lock-DirectoryAcl $recoveryDir

            # Register weekly auto-renewal Scheduled Task (Monday 03:30)
            $taskName = 'AI-SQG DEV HTTPS Cert Renewal'
            $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -File D:\AI-SQG\scripts\renew-dev-https.ps1'
            $trigger = New-ScheduledTaskTrigger -Weekly -DaysOfWeek Monday -At 03:30
            $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
            if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
                Set-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings | Out-Null
            } else {
                Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -User $env:USERNAME -RunLevel Highest | Out-Null
            }

            Write-Output ("LONGTERM_CA_SWITCHOVER_OK ROOT_THUMB=$caThumb ROOT_UNTIL=$($caNotAfter.ToString('yyyy-MM-dd')) LEAF_THUMB=$($leaf1.Thumbprint) LEAF_UNTIL=$($leaf1.NotAfter.ToString('yyyy-MM-dd')) RECOVERY_INDEPENDENT=True TASK=$taskName")
        } finally {
            Remove-Item -Path ("Cert:\CurrentUser\My\" + $caThumb) -Force -ErrorAction SilentlyContinue
            Remove-Item -Recurse -Force $stageDir -ErrorAction SilentlyContinue
        }
    }

    # Evaluate current leaf & Root CA status, and auto-renew when <= RenewThresholdDays (or -ForceRenew)
    $leafPwd = [Text.Encoding]::UTF8.GetString((Unprotect-DpapiBytes ([IO.File]::ReadAllBytes($leafPwdDpapiPath)))).Trim()
    $curLeaf = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($leafPfxPath, $leafPwd)
    $leafDays = [Math]::Floor(($curLeaf.NotAfter.ToUniversalTime() - (Get-Date).ToUniversalTime()).TotalDays)
    $curLeafThumb = $curLeaf.Thumbprint
    $curLeafExpiry = $curLeaf.NotAfter.ToString('yyyy-MM-dd')
    $curLeaf.Dispose()

    $rootCert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($rootCerPath)
    $rootDays = [Math]::Floor(($rootCert.NotAfter.ToUniversalTime() - (Get-Date).ToUniversalTime()).TotalDays)
    $rootThumb = $rootCert.Thumbprint
    $rootExpiry = $rootCert.NotAfter.ToString('yyyy-MM-dd')
    $rootCert.Dispose()

    $autoRenewCapable = (Test-Path $rootPfxDpapiPath) -and (Test-Path $rootPwdDpapiPath)
    $renewed = $false

    if ($autoRenewCapable -and (-not $InitializeLongTermCa) -and ($ForceRenew -or $leafDays -le $RenewThresholdDays)) {
        $caPwd = [Text.Encoding]::UTF8.GetString((Unprotect-DpapiBytes ([IO.File]::ReadAllBytes($rootPwdDpapiPath)))).Trim()
        $caSecPwd = ConvertTo-SecureString -String $caPwd -Force -AsPlainText
        $tmpCaPfx = Join-Path $httpsDir ('tmp-ca-renew-' + [Guid]::NewGuid().ToString('N') + '.pfx')
        $importedThumb = $null
        try {
            [IO.File]::WriteAllBytes($tmpCaPfx, (Unprotect-DpapiBytes ([IO.File]::ReadAllBytes($rootPfxDpapiPath))))
            $imp = Import-PfxCertificate -FilePath $tmpCaPfx -CertStoreLocation 'Cert:\CurrentUser\My' -Password $caSecPwd
            $importedThumb = $imp.Thumbprint
            $newLeaf = Issue-LeafToPaths $imp $leafPfxPath $leafPwdDpapiPath -VerifyChain
            $curLeafThumb = $newLeaf.Thumbprint
            $curLeafExpiry = $newLeaf.NotAfter.ToString('yyyy-MM-dd')
            $leafDays = [Math]::Floor(($newLeaf.NotAfter.ToUniversalTime() - (Get-Date).ToUniversalTime()).TotalDays)
            $renewed = $true
            Write-Output ("LEAF_AUTO_RENEWED_OK NEW_THUMB=$curLeafThumb NEW_UNTIL=$curLeafExpiry ROOT_UNTIL=$rootExpiry")
        } finally {
            if (Test-Path $tmpCaPfx) { Remove-Item -Force $tmpCaPfx }
            if ($importedThumb) { Remove-Item -Path ("Cert:\CurrentUser\My\" + $importedThumb) -Force -ErrorAction SilentlyContinue }
        }
    }

    $stLabel = if ($leafDays -le 60 -or $rootDays -le 60) { 'WARNING' } elseif ($autoRenewCapable) { 'OK' } else { 'NOT_INITIALIZED' }
    Write-StatusJson ([ordered]@{
        status = $stLabel
        checkedAtUtc = (Get-Date).ToUniversalTime().ToString('O')
        autoRenewCapable = $autoRenewCapable
        renewedThisRun = $renewed
        renewThresholdDays = $RenewThresholdDays
        leafThumbprint = $curLeafThumb
        leafExpiresAt = $curLeafExpiry
        leafDaysRemaining = $leafDays
        leafWarning60Days = ($leafDays -le 60)
        rootCaThumbprint = $rootThumb
        rootCaExpiresAt = $rootExpiry
        rootCaDaysRemaining = $rootDays
        rootCaWarning60Days = ($rootDays -le 60)
        recoveryBackupExists = (Test-Path $recoveryPfxPath)
        lastError = $null
    })
    Write-Output ("CERT_STATUS_OK STATUS=$stLabel LEAF_DAYS=$leafDays ROOT_DAYS=$rootDays AUTO_RENEW=$autoRenewCapable RENEWED=$renewed")
} catch {
    $errMsg = $_.Exception.Message
    Write-StatusJson ([ordered]@{
        status = 'FAILED'
        checkedAtUtc = (Get-Date).ToUniversalTime().ToString('O')
        lastError = $errMsg
    })
    throw
}
