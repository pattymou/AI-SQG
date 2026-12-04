"""Interactive local DEV Shared Identity configuration tool (zero secrets in CLI args, env, logs, or chat).

Stores OIDC client_secret encrypted via Windows CurrentUser DPAPI in:
  artifacts/local-secrets/shared-identity-secret.dpapi
Stores non-secret OIDC metadata & HTTPS callback URI in:
  artifacts/local-secrets/shared-identity.dev.json
Optionally appends HTTPS reverse proxy host and trustedProxy IP to:
  artifacts/local-secrets/lan-entry.dev.json
"""
import getpass
import json
from pathlib import Path
from urllib.parse import urlparse
from postgres_dev import ROOT, dpapi

SECRETS = ROOT / 'artifacts/local-secrets'
CFG_PATH = SECRETS / 'shared-identity.dev.json'
SECRET_PATH = SECRETS / 'shared-identity-secret.dpapi'
LAN_PATH = SECRETS / 'lan-entry.dev.json'


def main():
    print('=== AI-SQG DEV Shared Identity 安全設定（密碼/Secret 不留存明文） ===')
    default_issuer = (json.loads(CFG_PATH.read_text(encoding='utf-8')).get('issuer') if CFG_PATH.exists() else None) or 'https://identity.example.invalid:7443/'
    issuer = input(f'Shared Identity Issuer [{default_issuer}]: ').strip() or default_issuer
    client_id = input('AI-SQG OIDC Client ID [ai-sqg-dev]: ').strip() or 'ai-sqg-dev'
    lan_ip = (json.loads(LAN_PATH.read_text(encoding='utf-8')).get('listenIp') if LAN_PATH.exists() else None) or '192.0.2.10'
    default_https = f'https://{lan_ip}:5443'
    https_base = (input(f'AI-SQG HTTPS 入口網址 [{default_https}]: ').strip() or default_https).rstrip('/')
    u = urlparse(https_base)
    if u.scheme != 'https' or not u.hostname:
        raise SystemExit('ERROR: AI-SQG OIDC 入口必須為有效 HTTPS 網址，禁止跨機明文 HTTP callback。')
    proxy_ip = input('公司 HTTPS 反向代理來源 IP（若需加入 TrustedProxies，可留空）: ').strip()
    admin_claim_type = input('Shared Identity Admin Claim Type [csit_roles]: ').strip() or 'csit_roles'
    admin_claim_value = input('Shared Identity Admin Claim Value [Admin]: ').strip() or 'Admin'

    secret_val = getpass.getpass('請輸入 AI-SQG OIDC Client Secret（輸入不顯示）: ').strip()
    if len(secret_val) < 8:
        raise SystemExit('ERROR: Client Secret 長度不足。')

    SECRETS.mkdir(parents=True, exist_ok=True)
    SECRET_PATH.write_bytes(dpapi(secret_val.encode('utf-8')))

    base_iss = issuer.rstrip('/')
    cfg = {
        'issuer': base_iss + '/',
        'authorizationEndpoint': base_iss + '/connect/authorize',
        'tokenEndpoint': base_iss + '/connect/token',
        'endSessionEndpoint': base_iss + '/connect/logout',
        'jwksUri': base_iss + '/.well-known/jwks',
        'clientId': client_id,
        'callbackUri': https_base + '/signin-oidc',
        'postLogoutRedirectUri': https_base + '/signout-callback-oidc',
        'scopes': ['openid', 'profile', 'email'],
        'adminClaimType': admin_claim_type,
        'adminClaimValue': admin_claim_value,
    }
    CFG_PATH.write_text(json.dumps(cfg, indent=2, ensure_ascii=False), encoding='utf-8')

    if LAN_PATH.exists():
        lan = json.loads(LAN_PATH.read_text(encoding='utf-8'))
        hosts = lan.setdefault('allowedHosts', [])
        if u.hostname not in hosts:
            hosts.append(u.hostname)
        proxies = lan.setdefault('trustedProxies', [])
        if proxy_ip and proxy_ip not in proxies:
            proxies.append(proxy_ip)
        LAN_PATH.write_text(json.dumps(lan, indent=2, ensure_ascii=False), encoding='utf-8')

    print('OK: 已完成 DPAPI 加密儲存 shared-identity-secret.dpapi 與 shared-identity.dev.json。')
    print('請重新啟動排程工作 AI-SQG DEV Host，即可於 ' + https_base + '/login 進行真實 CSIT 登入驗證。')


if __name__ == '__main__':
    main()
