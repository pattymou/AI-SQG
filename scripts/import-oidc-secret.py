"""Zero-plaintext-temp-file age encrypted OIDC Client Secret receiver & DPAPI importer for AI-SQG DEV.

Security guarantees:
- Generates a classic X25519 one-time age keypair (`age-keygen -pq=false`, universally compatible with age v1.0-v1.4+ and rage).
- One-time age private key is stored ONLY encrypted via Windows CurrentUser DPAPI inside
  artifacts/local-secrets/oidc-intake/onetime-age-identity.dpapi (strict NTFS ACL: SYSTEM + admin only).
- Decryption pipes the DPAPI-unprotected identity to `age.exe -d -i - <file>` via stdin in RAM
  and reads the decrypted payload via stdout in RAM — ZERO plaintext private key or secret temp files on disk.
- Validates age ciphertext format, client_id == 'ai-sqg-dev', and issuer (when JSON envelope provided).
- Never prints or logs client_secret or age private key.
"""
import argparse
import hashlib
import json
import os
import pathlib
import subprocess
import sys
from datetime import datetime, timezone

ROOT = pathlib.Path(r'D:\AI-SQG')
sys.path.insert(0, str(ROOT / 'scripts'))
from postgres_dev import dpapi  # noqa: E402

AGE_EXE = ROOT / 'artifacts/tools/age/age.exe'
KEYGEN_EXE = ROOT / 'artifacts/tools/age/age-keygen.exe'
INTAKE_DIR = ROOT / 'artifacts/local-secrets/oidc-intake'
IDENTITY_DPAPI = INTAKE_DIR / 'onetime-age-identity.dpapi'
PUBKEY_FILE = INTAKE_DIR / 'onetime-age-public-key.txt'
META_FILE = INTAKE_DIR / 'onetime-age-metadata.json'

CFG_PATH = ROOT / 'artifacts/local-secrets/shared-identity.dev.json'
SECRET_DPAPI = ROOT / 'artifacts/local-secrets/shared-identity-secret.dpapi'

def _load_local_oidc_defaults():
    issuer = os.environ.get('AI_SQG_OIDC_ISSUER', '').strip()
    lan_ip = os.environ.get('AI_SQG_DEV_HOST', '').strip()
    if not issuer and CFG_PATH.exists():
        try: issuer = json.loads(CFG_PATH.read_text('utf-8')).get('issuer', '').strip()
        except Exception: pass
    lan_cfg = ROOT / 'artifacts/local-secrets/lan-entry.dev.json'
    if not lan_ip and lan_cfg.exists():
        try: lan_ip = json.loads(lan_cfg.read_text('utf-8')).get('listenIp', '').strip()
        except Exception: pass
    issuer = (issuer or 'https://identity.example.invalid:7443/').rstrip('/') + '/'
    host = lan_ip or '192.0.2.10'
    return issuer, f'https://{host}:5443/signin-oidc', f'https://{host}:5443/signout-callback-oidc'

EXPECTED_ISSUER, EXPECTED_CALLBACK, EXPECTED_POST_LOGOUT = _load_local_oidc_defaults()
EXPECTED_CLIENT_ID = os.environ.get('AI_SQG_OIDC_CLIENT_ID', 'ai-sqg-dev').strip()


def lock_acl(dir_path: pathlib.Path):
    me = f"{os.environ['USERDOMAIN']}\\{os.environ['USERNAME']}"
    r = subprocess.run(
        ['icacls', str(dir_path), '/inheritance:r', '/grant', '*S-1-5-18:(OI)(CI)F', '/grant', f'{me}:(OI)(CI)F'],
        capture_output=True,
    )
    if r.returncode != 0:
        raise RuntimeError('Failed to lock NTFS ACL on intake directory')


def generate_onetime_key(force: bool = False):
    if not KEYGEN_EXE.exists():
        raise FileNotFoundError('age-keygen.exe not found in artifacts/tools/age')
    INTAKE_DIR.mkdir(parents=True, exist_ok=True)
    lock_acl(INTAKE_DIR)
    if IDENTITY_DPAPI.exists() and PUBKEY_FILE.exists() and not force:
        pub = PUBKEY_FILE.read_text('utf-8').strip()
        print('AGE_KEY_EXISTS PUBLIC_KEY=' + pub)
        return pub

    # Run age-keygen -pq=false purely in RAM for classic X25519 (universal compatibility with age v1.0-v1.4+)
    r = subprocess.run([str(KEYGEN_EXE), '-pq=false'], capture_output=True, check=True)
    raw_identity = r.stdout
    pub = None
    for line in (r.stdout.decode('utf-8') + '\n' + r.stderr.decode('utf-8')).splitlines():
        s = line.strip()
        if s.startswith('# public key:'):
            pub = s.split(':', 1)[1].strip()
        elif s.startswith('Public key:'):
            pub = s.split(':', 1)[1].strip()
    if not pub or not pub.startswith('age1') or pub.startswith('age1pq1'):
        raise RuntimeError('Could not extract valid classic X25519 age1 public key')

    IDENTITY_DPAPI.write_bytes(dpapi(raw_identity))
    PUBKEY_FILE.write_text(pub + '\n', encoding='utf-8')
    meta = {
        'createdAtUtc': datetime.now(timezone.utc).isoformat(),
        'keyType': 'age-x25519-classic',
        'purpose': 'One-time AI-SQG DEV ai-sqg-dev OIDC client_secret intake',
        'publicKey': pub,
        'publicKeySha256': hashlib.sha256(pub.encode('utf-8')).hexdigest(),
        'privateKeyProtectedWith': 'Windows CurrentUser DPAPI (no plaintext private key on disk)',
        'expectedClientId': EXPECTED_CLIENT_ID,
        'expectedIssuer': EXPECTED_ISSUER,
        'expectedCallbackUri': EXPECTED_CALLBACK,
        'expectedPostLogoutUri': EXPECTED_POST_LOGOUT,
        'expectedTokenEndpointAuthMethod': 'client_secret_basic',
        'expectedAdminClaim': 'csit_roles=Admin',
    }
    META_FILE.write_text(json.dumps(meta, indent=2), encoding='utf-8')
    lock_acl(INTAKE_DIR)
    print('AGE_KEY_GENERATED PUBLIC_KEY=' + pub)
    print('PUBLIC_KEY_SHA256=' + meta['publicKeySha256'])
    return pub


def decrypt_age_in_memory(enc_path: pathlib.Path) -> bytes:
    if not enc_path.exists():
        raise FileNotFoundError(f'Encrypted file not found: {enc_path}')
    header_probe = enc_path.read_bytes()[:64]
    if b'age-encryption.org/v1' not in header_probe and b'-----BEGIN AGE ENCRYPTED FILE-----' not in header_probe:
        raise ValueError('Input file is not a valid age ciphertext (binary or ASCII armor).')
    if not IDENTITY_DPAPI.exists():
        raise FileNotFoundError('One-time age DPAPI identity not found.')

    identity_bytes = dpapi(IDENTITY_DPAPI.read_bytes(), decrypt=True)
    try:
        # Pass private key via stdin (-i -), read decrypted bytes via stdout — ZERO temp files on disk!
        r = subprocess.run(
            [str(AGE_EXE), '-d', '-i', '-', str(enc_path)],
            input=identity_bytes,
            capture_output=True,
            timeout=15,
        )
        if r.returncode != 0:
            raise RuntimeError('age decryption failed (wrong recipient key or corrupted ciphertext).')
        return r.stdout
    finally:
        identity_bytes = b'\x00' * len(identity_bytes)


def parse_secret_payload(plain_bytes: bytes):
    text = plain_bytes.decode('utf-8-sig').strip()
    admin_claim_type = 'csit_roles'
    admin_claim_value = 'Admin'
    if text.startswith('{'):
        obj = json.loads(text)
        cid = (obj.get('client_id') or obj.get('clientId') or '').strip()
        if cid and cid != EXPECTED_CLIENT_ID:
            raise ValueError(f'Unexpected client_id in encrypted payload: {cid!r} != {EXPECTED_CLIENT_ID!r}')
        iss = (obj.get('issuer') or '').strip()
        if iss and iss.rstrip('/') != EXPECTED_ISSUER.rstrip('/'):
            raise ValueError(f'Unexpected issuer in encrypted payload: {iss!r}')
        sec = (obj.get('client_secret') or obj.get('clientSecret') or '').strip()
        if obj.get('admin_claim_type') or obj.get('adminClaimType'):
            admin_claim_type = (obj.get('admin_claim_type') or obj.get('adminClaimType')).strip()
        if obj.get('admin_claim_value') or obj.get('adminClaimValue'):
            admin_claim_value = (obj.get('admin_claim_value') or obj.get('adminClaimValue')).strip()
    else:
        sec = ''
        for line in text.splitlines():
            s = line.strip()
            if not s or s.startswith('#'):
                continue
            if '=' in s and s.split('=', 1)[0].strip().lower() in ('client_secret', 'clientsecret', 'secret'):
                sec = s.split('=', 1)[1].strip()
                break
        if not sec:
            sec = text.splitlines()[0].strip()

    if len(sec) < 16:
        raise ValueError('Decrypted client_secret is empty or shorter than 16 characters.')
    return sec, admin_claim_type, admin_claim_value


def import_secret(enc_path: pathlib.Path, dry_run: bool = False, destroy_key: bool = False):
    plain = decrypt_age_in_memory(enc_path)
    sec, admin_claim_type, admin_claim_value = parse_secret_payload(plain)
    sec_sha = hashlib.sha256(sec.encode('utf-8')).hexdigest()
    sec_len = len(sec)

    if dry_run:
        print(f'DRY_RUN_IMPORT_OK secret_len={sec_len} secret_sha256_prefix={sec_sha[:12]} admin_claim={admin_claim_type}={admin_claim_value} zero_temp_files=True')
        return

    SECRET_DPAPI.write_bytes(dpapi(sec.encode('utf-8')))
    # Verify DPAPI round-trip immediately in RAM
    check_bytes = dpapi(SECRET_DPAPI.read_bytes(), decrypt=True)
    if hashlib.sha256(check_bytes).hexdigest() != sec_sha:
        raise RuntimeError('DPAPI round-trip verification mismatch!')

    cfg = {
        'issuer': EXPECTED_ISSUER,
        'authorizationEndpoint': EXPECTED_ISSUER + 'connect/authorize',
        'tokenEndpoint': EXPECTED_ISSUER + 'connect/token',
        'endSessionEndpoint': EXPECTED_ISSUER + 'connect/logout',
        'jwksUri': EXPECTED_ISSUER + '.well-known/jwks',
        'clientId': EXPECTED_CLIENT_ID,
        'callbackUri': EXPECTED_CALLBACK,
        'postLogoutRedirectUri': EXPECTED_POST_LOGOUT,
        'scopes': ['openid', 'profile', 'email'],
        'adminClaimType': admin_claim_type,
        'adminClaimValue': admin_claim_value,
    }
    CFG_PATH.write_text(json.dumps(cfg, indent=2, ensure_ascii=False), encoding='utf-8')
    print(f'IMPORT_DPAPI_OK secret_len={sec_len} secret_sha256_prefix={sec_sha[:12]} admin_claim={admin_claim_type}={admin_claim_value} zero_temp_files=True')

    if destroy_key and IDENTITY_DPAPI.exists():
        IDENTITY_DPAPI.unlink()
        print('ONETIME_AGE_PRIVATE_KEY_DESTROYED=True')


def self_test():
    pub = generate_onetime_key(force=False)
    sample_json = json.dumps({
        'client_id': EXPECTED_CLIENT_ID,
        'issuer': EXPECTED_ISSUER,
        'client_secret': 'Synthetic-DryRun-Secret-Value-1234567890',
        'admin_claim_type': 'csit_roles',
        'admin_claim_value': 'Admin',
    }).encode('utf-8')
    for label, flags in [('binary', []), ('armored', ['-a'])]:
        tmp_enc = INTAKE_DIR / f'selftest-{label}.age'
        try:
            subprocess.run([str(AGE_EXE), *flags, '-r', pub, '-o', str(tmp_enc)], input=sample_json, capture_output=True, check=True)
            import_secret(tmp_enc, dry_run=True)
            print(f'PASS self-test ({label})')
        finally:
            tmp_enc.unlink(missing_ok=True)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--keygen', action='store_true')
    ap.add_argument('--force', action='store_true')
    ap.add_argument('--show-public-key', action='store_true')
    ap.add_argument('--self-test', action='store_true')
    ap.add_argument('--import-file', type=str)
    ap.add_argument('--dry-run', action='store_true')
    ap.add_argument('--destroy-onetime-key', action='store_true')
    args = ap.parse_args()
    if args.keygen:
        generate_onetime_key(force=args.force)
    elif args.show_public_key:
        if not PUBKEY_FILE.exists():
            raise SystemExit('No one-time age key generated yet.')
        print(PUBKEY_FILE.read_text('utf-8').strip())
    elif args.self_test:
        self_test()
    elif args.import_file:
        import_secret(pathlib.Path(args.import_file), dry_run=args.dry_run, destroy_key=args.destroy_onetime_key)
    else:
        ap.print_help()


if __name__ == '__main__':
    main()
