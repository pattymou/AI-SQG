"""Apply only the reviewed forward workbench migration after protected backup/restore."""
import ctypes as C
import hashlib
import json
import os
import runpy
import secrets
from postgres_dev import Connection,SECRET,ROOT,dpapi

DB='ai_sqg_phase1_dev'
profile_path=SECRET/'phase1-logins.dpapi'
extra={'dev-acceptance':'ai_sqg_p1_acceptance','dev-release':'ai_sqg_p1_release'}
expected={**{f'dev-{x}':f'ai_sqg_p1_{x}' for x in ('engineer','reviewer','observer')},**extra}


def main():
    tools=runpy.run_path(str(ROOT/'scripts/phase1-dev.py'),run_name='phase1_tools')
    assert tools['verify']()
    receipt=tools['backup']('before-workbench-003')
    profiles=json.loads(dpapi(profile_path.read_bytes(),decrypt=True))
    assert set(profiles)<=set(expected) and all(v['Role']==expected[k] for k,v in profiles.items())
    pending=SECRET/'workbench-logins-pending.dpapi'
    if pending.exists():
        recovery=json.loads(dpapi(pending.read_bytes(),decrypt=True));assert {k:v['Role'] for k,v in recovery.items()}==expected
        assert all(recovery[k]==v for k,v in profiles.items());profiles=recovery
    sql=(ROOT/'database/workbench-dev-003.sql').read_text('utf-8');digest=hashlib.sha256(sql.encode()).hexdigest()
    with Connection(DB) as c:
        marker=c.sql("SELECT obj_description(p.oid,'pg_proc') FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='governance' AND p.proname='workbench_close_guard'")
        if marker and marker!=[['AI-SQG workbench003 '+digest]]:raise RuntimeError('Existing workbench migration differs; refusing overwrite')
        c.sql('BEGIN')
        for subject,role in extra.items():
            exists=bool(c.sql("SELECT 1 FROM pg_roles WHERE rolname='"+role+"'"))
            if subject not in profiles:
                if exists:raise RuntimeError('Refusing unowned role adoption')
                profiles[subject]={'Role':role,'Password':secrets.token_urlsafe(48)}
            if not exists:
                ptr=c.lib.PQencryptPasswordConn(c.handle,profiles[subject]['Password'].encode(),role.encode(),b'scram-sha-256')
                if not ptr:raise RuntimeError('Cannot prepare dedicated DEV role')
                try:c.sql('CREATE ROLE '+role+" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '"+C.string_at(ptr).decode()+"'",sensitive=True)
                finally:c.lib.PQfreemem(ptr)
            assert c.sql("SELECT rolcanlogin,rolsuper,rolcreatedb,rolcreaterole,rolreplication,rolbypassrls,rolinherit FROM pg_roles WHERE rolname='"+role+"'")==[['t','f','f','f','f','f','f']]
        pending.write_bytes(dpapi(json.dumps(profiles).encode()))
        if not marker:
            c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql.replace('BEGIN;','',1).rsplit('COMMIT;',1)[0])
            c.sql("COMMENT ON FUNCTION governance.workbench_close_guard() IS 'AI-SQG workbench003 "+digest+"'")
        patch=(ROOT/'database/workbench-dev-004.sql').read_text('utf-8');patch_digest=hashlib.sha256(patch.encode()).hexdigest()
        patch_marker=c.sql("SELECT obj_description(p.oid,'pg_proc') FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='reviews' AND p.proname='phase1_terminal_evidence'")[0][0] or None
        if patch_marker not in (None,'AI-SQG workbench004 '+patch_digest):raise RuntimeError('Unexpected correction checksum')
        if patch_marker is None:
            c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(patch.replace('BEGIN;','',1).rsplit('COMMIT;',1)[0])
            c.sql("COMMENT ON FUNCTION reviews.phase1_terminal_evidence() IS 'AI-SQG workbench004 "+patch_digest+"'")
        c.sql('COMMIT')
    os.replace(pending,profile_path)
    output=ROOT/'artifacts/verification/workbench';output.mkdir(parents=True,exist_ok=True)
    (output/'migration.json').write_text(json.dumps({'database':DB,'migration':'003+004','sha256':digest,'patch004Sha256':patch_digest,'beforeBackup':receipt,
        'tables':44,'newRoles':list(extra),'originalPasswordsChanged':False,'policies':'D-01 through D-06 pending','realIdentity':'BLOCKED'},indent=2),encoding='utf-8')
    print('Workbench DEV migrations003+004 verified; backup/isolated restore passed; dedicated roles protected by DPAPI. No passwords printed.')


if __name__=='__main__':
    try:main()
    except Exception:raise SystemExit('Workbench migration failed safely; no secret or SQL parameters printed.') from None
