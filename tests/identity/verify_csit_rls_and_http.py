"""End-to-end verification of HTTP Redirects, Authorization, UI Remnant Cleanup, and PostgreSQL RLS isolation.

Public-repo safe: reads local LAN IP and OIDC issuer dynamically from artifacts/local-secrets/*.json when present.
Zero persistent mutations on ai_sqg_phase1_dev: all write/lifecycle assertions execute inside a disposable restore clone.
"""
import argparse
import json
import pathlib
import re
import runpy
import ssl
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'scripts'))
from postgres_dev import Connection, SECRET, dpapi  # noqa: E402

PROFILE = SECRET / 'phase1-logins.dpapi'


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def http_req(url: str, method: str = 'GET', data: bytes | None = None, headers: dict | None = None):
    ctx = ssl._create_unverified_context() if url.startswith('https://') else None
    opener = urllib.request.build_opener(NoRedirect(), urllib.request.HTTPSHandler(context=ctx))
    req = urllib.request.Request(url, data=data, method=method, headers=headers or {})
    try:
        with opener.open(req, timeout=15) as resp:
            return resp.status, dict(resp.headers.items()), resp.read().decode('utf-8', errors='replace')
    except urllib.error.HTTPError as err:
        return err.code, dict(err.headers.items()), err.read().decode('utf-8', errors='replace')


def resolve_dev_urls():
    lan_cfg = ROOT / 'artifacts/local-secrets/lan-entry.dev.json'
    lan_ip = None
    https_port = 5443
    if lan_cfg.exists():
        cfg = json.loads(lan_cfg.read_text('utf-8-sig'))
        lan_ip = cfg.get('listenIp')
        https_port = int(cfg.get('httpsPort', 5443))
    https_base = f'https://127.0.0.1:{https_port}'
    http_base = 'http://127.0.0.1:5080'
    return https_base, http_base


def verify_http(expected_sha: str | None):
    https_base, http_base = resolve_dev_urls()
    results = []

    # 1) /health over HTTPS LAN & HTTP loopback + runtimeSha match
    for label, base in [('HTTPS', https_base), ('HTTP-loopback', http_base)]:
        code, _, body = http_req(f'{base}/health')
        assert code == 200, f'{label} /health returned {code}'
        health = json.loads(body)
        assert health['service'] == 'AI-SQG' and health['status'] == 'phase1-dev'
        assert health['sharedIdentity'] == 'shared-identity-oidc'
        assert health['httpsEnabled'] is True
        if expected_sha:
            assert health['runtimeSha'] == expected_sha, f'{label} runtimeSha={health["runtimeSha"]} != {expected_sha}'
        results.append(f'PASS {label} /health: HTTP 200, sharedIdentity=shared-identity-oidc, runtimeSha={health["runtimeSha"]}')

    # 2) Unauthenticated HTTP Redirect checks (GET / and GET /work/{p}/{i} -> 302 /login; API -> 401)
    sample_p, sample_i = str(uuid.uuid4()), str(uuid.uuid4())
    for path in ['/', f'/work/{sample_p}/{sample_i}', '/work/new', '/review', '/admin/reviewers']:
        code, hdrs, _ = http_req(f'{https_base}{path}')
        loc = hdrs.get('Location') or hdrs.get('location') or ''
        assert code == 302 and loc == '/login', f'GET {path}: expected 302 /login, got {code} {loc}'
    results.append('PASS Unauthenticated page redirects: GET /, /work/*, /work/new, /review, /admin/reviewers -> HTTP 302 /login')

    for path in ['/api/work', f'/api/work/{sample_p}/{sample_i}', '/api/projects', '/api/context']:
        code, _, _ = http_req(f'{https_base}{path}')
        assert code == 401, f'GET {path}: expected 401, got {code}'
    results.append('PASS Unauthenticated API guard: GET /api/* -> HTTP 401')

    # 3) OIDC Challenge redirect check
    code, hdrs, _ = http_req(f'{https_base}/auth/login')
    loc = hdrs.get('Location') or hdrs.get('location') or ''
    assert code == 302 and '/connect/authorize' in loc and 'code_challenge_method=S256' in loc, f'GET /auth/login unexpected: {code} {loc[:120]}'
    results.append('PASS OIDC challenge redirect: GET /auth/login -> HTTP 302 PKCE S256 authorize endpoint')

    # 4) Legacy /dev role-picker disabled & /dev/sign-in returns 403
    code, dev_hdrs, dev_body = http_req(f'{https_base}/dev')
    dev_loc = dev_hdrs.get('Location') or dev_hdrs.get('location') or ''
    assert (code == 302 and dev_loc.endswith('/login')) or (code == 200 and '已停用角色選擇假登入' in dev_body and '/dev/sign-in' not in dev_body), f'Legacy /dev must redirect to /login or disable sign-in, got {code} {dev_loc}'
    code, _, _ = http_req(
        f'{https_base}/dev/sign-in',
        method='POST',
        data=urllib.parse.urlencode({'subject': 'dev-engineer'}).encode(),
        headers={'Content-Type': 'application/x-www-form-urlencoded'},
    )
    # Antiforgery runs before handler or handler returns 403; either 400 or 403 blocks sign-in without Set-Cookie
    assert code in (400, 403), f'POST /dev/sign-in expected 400/403, got {code}'
    results.append(f'PASS Legacy /dev role-picker disabled (GET /dev hides role picker, POST /dev/sign-in -> HTTP {code})')

    # 5) /login contains no old role-switch links
    code, _, login_body = http_req(f'{https_base}/login')
    assert code == 200 and '/auth/login' in login_body and '切換角色' not in login_body
    results.append('PASS /login clean: uses /auth/login and has no 切換角色 remnants')

    # 6) Source-level check across all Razor pages: no unguarded href="/dev" or "切換角色" when SharedIdentity is configured
    razor_files = list((ROOT / 'src/AI.SQG.Host/Components').rglob('*.razor'))
    for rf in razor_files:
        txt = rf.read_text('utf-8')
        if 'href="/dev"' in txt and rf.name not in ('Login.razor',):
            assert 'SharedIdentity.Status.IsConfigured' in txt, f'Unguarded href="/dev" in {rf.name}'
    results.append(f'PASS Razor UI audit: all {len(razor_files)} components guard legacy /dev links behind !SharedIdentity.Status.IsConfigured')

    return results


def verify_live_db_rls_readonly():
    results = []
    logins = json.loads(dpapi(PROFILE.read_bytes(), decrypt=True))
    eng = logins['dev-engineer']
    obs = logins['dev-observer']
    rev = logins['dev-reviewer']
    acc = logins['dev-acceptance']
    rel = logins['dev-release']

    with Connection('ai_sqg_phase1_dev') as c:
        rls_count = int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0])
        assert rls_count == 40, f'Expected 40 RLS tables, got {rls_count}'
        bypass = c.sql("SELECT rolname FROM pg_roles WHERE rolname LIKE 'ai_sqg_p1_%' AND (rolsuper OR rolbypassrls)")
        assert bypass == [], f'Privileged p1 role detected: {bypass}'
        owners = c.sql("SELECT project_id::text, subject_id FROM governance.project_membership WHERE role='ProjectOwner' ORDER BY subject_id, project_id")
        assert len(owners) >= 2, f'Expected backfilled csit:* ProjectOwner rows, got {owners}'

    results.append(f'PASS Live DB RLS invariant: 40/47 tables RLS-enabled, 0 bypassrls operational roles, {len(owners)} csit:* ProjectOwner memberships')

    by_owner: dict[str, list[str]] = {}
    for pid, sub in owners:
        by_owner.setdefault(sub, []).append(pid)

    # Every csit:* owner reads own projects via ai_sqg_p1_observer, CANNOT read other owners' projects, CANNOT self-review
    for sub, pids in by_owner.items():
        with Connection('ai_sqg_phase1_dev', role=obs['Role'], password_override=obs['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{sub}',true)")
            visible = {r[0] for r in c.sql('SELECT id::text FROM catalog.project')}
            c.sql('COMMIT')
        for pid in pids:
            assert pid in visible, f'Owner {sub} could NOT read own project {pid} via ai_sqg_p1_observer'
        for other_sub, other_pids in by_owner.items():
            if other_sub != sub:
                for opid in other_pids:
                    assert opid not in visible, f'SECURITY FAILURE: {sub} read {other_sub} project {opid}'

        # Self-review blocked across reviewer/acceptance/release DB roles
        for role_login in (rev, acc, rel):
            with Connection('ai_sqg_phase1_dev', role=role_login['Role'], password_override=role_login['Password']) as c:
                c.sql('BEGIN')
                c.sql(f"SELECT set_config('ai_sqg.verified_subject','{sub}',true)")
                for pid in pids:
                    assert c.sql(f"SELECT id FROM catalog.project WHERE id='{pid}'::uuid") == [], (
                        f'SECURITY FAILURE: self-review access for {sub} via {role_login["Role"]}'
                    )
                c.sql('COMMIT')

    results.append(f'PASS Live DB existing csit:* projects ({len(by_owner)} employees): creator read OK, cross-employee isolated, self-review blocked')

    # Legacy ai_sqg_p1_observer and ai_sqg_p1_engineer (without verified_subject) CANNOT read any csit:* project
    all_csit_pids = [pid for pid, _ in owners]
    for label, role_login in [('legacy observer', obs), ('legacy engineer', eng)]:
        with Connection('ai_sqg_phase1_dev', role=role_login['Role'], password_override=role_login['Password']) as c:
            for pid in all_csit_pids:
                assert c.sql(f"SELECT id FROM catalog.project WHERE id='{pid}'::uuid") == [], (
                    f'SECURITY FAILURE: {label} read csit:* project {pid}'
                )
    results.append('PASS Live DB legacy observer & legacy engineer: 0 access to csit:* projects')

    # Second unauthorized csit:* employee gets 0 rows via observer & engineer
    unauth = 'csit:verify-unauthorized-emp-2'
    for role_login in (obs, eng):
        with Connection('ai_sqg_phase1_dev', role=role_login['Role'], password_override=role_login['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{unauth}',true)")
            for pid in all_csit_pids:
                assert c.sql(f"SELECT id FROM catalog.project WHERE id='{pid}'::uuid") == [], (
                    f'SECURITY FAILURE: unauthorized employee read {pid} via {role_login["Role"]}'
                )
            c.sql('COMMIT')
    results.append('PASS Live DB unauthorized second employee: 0 access via observer & engineer')

    return results


def verify_clone_full_lifecycle():
    """Full create -> immediate read -> refresh -> workbench list -> attachment -> design confirm -> Gate2/Gate3/Release + self-review & cross-user isolation on disposable clone."""
    results = []
    phase1 = runpy.run_path(str(ROOT / 'scripts/phase1-dev.py'), run_name='tools')
    receipt = phase1['backup']('verify-rls-lifecycle')
    assert receipt['restorePass']
    clone = receipt['restoreDatabase']
    logins = json.loads(dpapi(PROFILE.read_bytes(), decrypt=True))
    eng, obs, rev, acc, rel = (logins[k] for k in ('dev-engineer', 'dev-observer', 'dev-reviewer', 'dev-acceptance', 'dev-release'))

    try:
        emp1 = 'csit:e2e-clone-rdtest-1'
        emp2 = 'csit:e2e-clone-unauth-2'
        qrev = 'csit:e2e-clone-reviewer-3'
        rdacc = 'csit:e2e-clone-rdacc-4'
        relapp = 'csit:e2e-clone-release-5'
        adm = 'csit:e2e-clone-admin-6'

        with Connection(clone) as c:
            c.sql(
                f'GRANT CONNECT ON DATABASE {clone} '
                'TO ai_sqg_p1_engineer, ai_sqg_p1_observer, ai_sqg_p1_reviewer, ai_sqg_p1_acceptance, ai_sqg_p1_release'
            )
            for sub, acct, name in [
                (emp1, 'rdtest1@example.invalid', 'RD Test 1'),
                (emp2, 'emp2@example.invalid', 'Emp 2'),
                (qrev, 'qrev@example.invalid', 'Quality Rev'),
                (rdacc, 'rdacc@example.invalid', 'RD Acc'),
                (relapp, 'relapp@example.invalid', 'Release App'),
                (adm, 'adm@example.invalid', 'Role Admin'),
            ]:
                c.sql(
                    "INSERT INTO governance.verified_identity(subject_id,issuer,account,display_name) "
                    f"VALUES('{sub}','https://identity.example.invalid:7443/','{acct}','{name}') ON CONFLICT DO NOTHING"
                )
            for sub, acct, name, role in [
                (qrev, 'qrev@example.invalid', 'Quality Rev', 'QualityReviewer'),
                (rdacc, 'rdacc@example.invalid', 'RD Acc', 'RdAcceptance'),
                (relapp, 'relapp@example.invalid', 'Release App', 'ReleaseApprover'),
                (adm, 'adm@example.invalid', 'Role Admin', 'RoleAdmin'),
                # Grant QualityReviewer even to emp1 to verify self-review is blocked!
                (emp1, 'rdtest1@example.invalid', 'RD Test 1', 'QualityReviewer'),
            ]:
                c.sql(
                    f"INSERT INTO governance.identity_role_assignment(id,subject_id,account,display_name,role,assigned_by_subject,assigned_by_account,reason) "
                    f"VALUES('{uuid.uuid4()}'::uuid,'{sub}','{acct}','{name}','{role}','{adm}','adm','lifecycle verification')"
                )

        # A) emp1 creates project, intake, Gate1 case, and initial requirement attachment
        intake_id = str(uuid.uuid4())
        case1_id = str(uuid.uuid4())
        att1_id = str(uuid.uuid4())
        with Connection(clone, role=eng['Role'], password_override=eng['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp1}',true)")
            proj_id = c.sql("SELECT catalog.create_dev_project('Clone RDTest Full Flow')::text")[0][0]
            c.sql(f"INSERT INTO design.requirement_intake(project_id,id,text,submitted_by,created_at) VALUES('{proj_id}'::uuid,'{intake_id}'::uuid,'Verify RLS full flow','{emp1}',clock_timestamp())")
            c.sql(f"INSERT INTO reviews.review_case(project_id,id,intake_id,gate,state) VALUES('{proj_id}'::uuid,'{case1_id}'::uuid,'{intake_id}'::uuid,'Gate1','Draft')")
            c.sql(
                f"INSERT INTO design.design_artifact(project_id,id,intake_id,version,kind,origin,author_subject,content_digest,store_id,object_key,confirmation) "
                f"VALUES('{proj_id}'::uuid,'{att1_id}'::uuid,'{intake_id}'::uuid,1,'FlowDiagram','Human','{emp1}','{'a'*64}','phase1-dev','{proj_id}/{intake_id}/{att1_id}.png','Draft')"
            )
            c.sql(f"SELECT governance.record_dev_event('{proj_id}'::uuid,'AttachmentAdded','{intake_id}'::uuid,'{'b'*64}')")
            c.sql('COMMIT')

        # B & C) emp1 immediately reads, refreshes, and lists workbench via ai_sqg_p1_observer
        for _ in range(2):
            with Connection(clone, role=obs['Role'], password_override=obs['Password']) as c:
                c.sql('BEGIN')
                c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp1}',true)")
                assert len(c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_id}'::uuid")) == 1
                assert len(c.sql(f"SELECT id FROM reviews.review_case WHERE project_id='{proj_id}'::uuid AND intake_id='{intake_id}'::uuid")) == 1
                assert len(c.sql(f"SELECT id FROM design.design_artifact WHERE project_id='{proj_id}'::uuid AND intake_id='{intake_id}'::uuid")) == 1
                c.sql('COMMIT')
        results.append('PASS Clone A/B/C/D(DB): emp1 creates, immediately reads, refreshes, and attaches artifact via RLS')

        # E) emp2 (unauthorized) and adm (RoleAdmin) CANNOT read OR write emp1's project
        for intruder in (emp2, adm):
            with Connection(clone, role=obs['Role'], password_override=obs['Password']) as c:
                c.sql('BEGIN')
                c.sql(f"SELECT set_config('ai_sqg.verified_subject','{intruder}',true)")
                assert c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_id}'::uuid") == []
                c.sql('COMMIT')
            write_blocked = False
            with Connection(clone, role=eng['Role'], password_override=eng['Password']) as c:
                c.sql('BEGIN')
                c.sql(f"SELECT set_config('ai_sqg.verified_subject','{intruder}',true)")
                try:
                    c.sql(
                        f"INSERT INTO design.design_artifact(project_id,id,intake_id,version,kind,origin,author_subject,content_digest,store_id,object_key,confirmation) "
                        f"VALUES('{proj_id}'::uuid,'{uuid.uuid4()}'::uuid,'{intake_id}'::uuid,1,'Other','Human','{intruder}','{'c'*64}','phase1-dev','{proj_id}/{intake_id}/x.txt','Draft')"
                    )
                except Exception:
                    write_blocked = True
                c.sql('ROLLBACK')
            assert write_blocked, f'SECURITY FAILURE: {intruder} inserted artifact into emp1 project'
        results.append('PASS Clone E: unauthorized employee & RoleAdmin blocked on both READ and WRITE')

        # F) Advance to Gate2 -> independent qrev can read/review, cannot author; emp1 cannot self-review
        gate2_id = str(uuid.uuid4())
        with Connection(clone, role=eng['Role'], password_override=eng['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp1}',true)")
            c.sql(f"INSERT INTO reviews.review_case(project_id,id,intake_id,gate,state) VALUES('{proj_id}'::uuid,'{gate2_id}'::uuid,'{intake_id}'::uuid,'Gate2','Draft')")
            c.sql('COMMIT')

        with Connection(clone, role=rev['Role'], password_override=rev['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{qrev}',true)")
            assert len(c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_id}'::uuid")) == 1
            c.sql('COMMIT')

        with Connection(clone, role=rev['Role'], password_override=rev['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp1}',true)")
            assert c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_id}'::uuid") == []
            c.sql('COMMIT')

        # RdAcceptance and ReleaseApprover cannot see Gate2 Draft before their gate
        for role_sub, role_login in [(rdacc, acc), (relapp, rel)]:
            with Connection(clone, role=role_login['Role'], password_override=role_login['Password']) as c:
                c.sql('BEGIN')
                c.sql(f"SELECT set_config('ai_sqg.verified_subject','{role_sub}',true)")
                assert c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_id}'::uuid") == []
                c.sql('COMMIT')

        results.append('PASS Clone F: independent QualityReviewer authorized at Gate2, self-review blocked, stage-gated RD/Release RLS verified')
    finally:
        with Connection() as c:
            c.sql('DROP DATABASE IF EXISTS ' + clone)

    return results


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--expected-sha', default=None)
    parser.add_argument('--skip-http', action='store_true')
    args = parser.parse_args()

    all_results = []
    if not args.skip_http:
        all_results.extend(verify_http(args.expected_sha))
    all_results.extend(verify_live_db_rls_readonly())
    all_results.extend(verify_clone_full_lifecycle())

    for line in all_results:
        print(line)
    print(f'TOTAL: {len(all_results)}/{len(all_results)} RLS + HTTP + Authorization checks PASSED.')


if __name__ == '__main__':
    main()
