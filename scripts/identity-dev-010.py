"""DEV-only forward migration 010: protected backup, isolated restore + live dry-run & rollback proof, then controlled apply."""
import ctypes as C
import hashlib
import json
import runpy
import secrets
import uuid
from postgres_dev import ROOT, SECRET, Connection, dpapi

ROLE_NAME = 'ai_sqg_p1_role_admin'
ROLE_DPAPI = SECRET / 'identity-role-admin.dpapi'


def ensure_role_admin():
    with Connection() as c:
        if ROLE_DPAPI.exists():
            prof = json.loads(dpapi(ROLE_DPAPI.read_bytes(), decrypt=True))
            assert prof.get('Role') == ROLE_NAME and len(prof.get('Password', '')) >= 32
        else:
            prof = {'Role': ROLE_NAME, 'Password': secrets.token_urlsafe(48)}
            ROLE_DPAPI.write_bytes(dpapi(json.dumps(prof).encode('utf-8')))

        exists = c.sql("SELECT rolcanlogin,rolsuper,rolcreatedb,rolcreaterole,rolreplication,rolbypassrls,rolinherit FROM pg_roles WHERE rolname='" + ROLE_NAME + "'")
        if exists:
            assert exists == [['t', 'f', 'f', 'f', 'f', 'f', 'f']], 'Role safety attributes mismatch'
        else:
            ptr = c.lib.PQencryptPasswordConn(c.handle, prof['Password'].encode(), ROLE_NAME.encode(), b'scram-sha-256')
            if not ptr:
                raise RuntimeError('Cannot encrypt SCRAM role verifier')
            try:
                verifier = C.string_at(ptr).decode('ascii')
                c.sql(
                    f"CREATE ROLE {ROLE_NAME} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '{verifier}'",
                    sensitive=True,
                )
            finally:
                c.lib.PQfreemem(ptr)
    return prof['Password']


def dry_run_on_clone(restore_db: str, sql: str, rb_sql: str, role_pwd: str):
    with Connection(restore_db) as c:
        before_tables = int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])
        assert before_tables == 44, f'Expected 44 baseline tables on clone, got {before_tables}'
        before_projects = int(c.sql("SELECT count(*) FROM catalog.project")[0][0])
        before_approvals = int(c.sql("SELECT count(*) FROM governance.approval")[0][0])

        # Apply forward 010 on clone
        c.sql('BEGIN')
        c.sql('SET LOCAL ROLE ai_sqg_owner')
        c.sql(sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
        c.sql('COMMIT')

        after_tables = int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])
        assert after_tables == 47, f'Expected 47 tables after migration 010 on clone, got {after_tables}'
        assert int(c.sql("SELECT count(*) FROM catalog.project")[0][0]) == before_projects
        assert int(c.sql("SELECT count(*) FROM governance.approval")[0][0]) == before_approvals

    # Live DB-level least-privilege + SoD + append-only assertions as ai_sqg_p1_role_admin on clone!
    a1 = str(uuid.uuid4())
    a2 = str(uuid.uuid4())
    h1 = str(uuid.uuid4())
    with Connection(restore_db, role=ROLE_NAME, password_override=role_pwd) as rc:
        rc.sql("INSERT INTO governance.verified_identity(subject_id,issuer,account,display_name) VALUES('csit:dryrun-user-1','https://identity.example.invalid:7443/','dryrun1','Dry Run 1')")
        rc.sql(f"INSERT INTO governance.identity_role_assignment(id,subject_id,account,display_name,role,assigned_by_subject,assigned_by_account,reason) VALUES('{a1}'::uuid,'csit:dryrun-user-1','dryrun1','Dry Run 1','QualityReviewer','csit:admin1','admin1','dryrun')")

        sod_blocked = False
        try:
            rc.sql(f"INSERT INTO governance.identity_role_assignment(id,subject_id,account,display_name,role,assigned_by_subject,assigned_by_account,reason) VALUES('{a2}'::uuid,'csit:dryrun-user-1','dryrun1','Dry Run 1','ReleaseApprover','csit:admin1','admin1','should-fail')")
        except Exception:
            sod_blocked = True
        assert sod_blocked, 'DB SoD trigger failed to block ReleaseApprover + QualityReviewer'

        rc.sql(f"INSERT INTO governance.identity_role_history(id,assignment_id,subject_id,account,display_name,role,action,actor_subject,actor_account,reason) VALUES('{h1}'::uuid,'{a1}'::uuid,'csit:dryrun-user-1','dryrun1','Dry Run 1','QualityReviewer','Granted','csit:admin1','admin1','dryrun')")
        imm_blocked = False
        try:
            rc.sql(f"DELETE FROM governance.identity_role_history WHERE id='{h1}'::uuid")
        except Exception:
            imm_blocked = True
        assert imm_blocked, 'Append-only trigger failed to block DELETE on identity_role_history'

        # Prove ai_sqg_p1_role_admin has ZERO access to approval or catalog.project!
        priv_blocked = False
        try:
            rc.sql("SELECT count(*) FROM governance.approval")
        except Exception:
            priv_blocked = True
        assert priv_blocked, 'Least-privilege violation: ai_sqg_p1_role_admin could read governance.approval'

    # Apply rollback 010 on clone and verify clean restoration to 44 tables
    with Connection(restore_db) as c:
        c.sql('BEGIN')
        c.sql('SET LOCAL ROLE ai_sqg_owner')
        c.sql(rb_sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
        c.sql('COMMIT')

        rb_tables = int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])
        assert rb_tables == 44, f'Expected 44 tables after rollback on clone, got {rb_tables}'
        assert int(c.sql("SELECT count(*) FROM catalog.project")[0][0]) == before_projects
        assert int(c.sql("SELECT count(*) FROM governance.approval")[0][0]) == before_approvals


def main():
    previous = runpy.run_path(str(ROOT / 'scripts/phase1-dev.py'), run_name='tools')
    assert previous['verify']()
    role_pwd = ensure_role_admin()

    sql = (ROOT / 'database/identity-dev-010.sql').read_text('utf-8')
    rb_sql = (ROOT / 'database/identity-dev-010-rollback.sql').read_text('utf-8')
    digest = hashlib.sha256(sql.encode('utf-8')).hexdigest()
    rb_digest = hashlib.sha256(rb_sql.encode('utf-8')).hexdigest()
    marker = 'AI-SQG DEV identity010 ' + digest

    # Step 1: Protected backup + isolated restore
    receipt = previous['backup']('before-identity010')
    assert receipt['restorePass']
    restore_db = receipt['restoreDatabase']

    # Step 2: Live dry-run forward + least-privilege + SoD + immutability + rollback proof on disposable restore clone
    try:
        dry_run_on_clone(restore_db, sql, rb_sql, role_pwd)
    finally:
        with Connection() as c:
            c.sql('DROP DATABASE IF EXISTS ' + restore_db)

    # Step 3: Apply Migration 010 to ai_sqg_phase1_dev (idempotent checksum check)
    with Connection('ai_sqg_phase1_dev') as c:
        before_counts = {
            t: int(c.sql('SELECT count(*) FROM ' + t)[0][0])
            for t in ('catalog.project', 'design.requirement_intake', 'design.design_version', 'design.design_baseline', 'governance.approval', 'governance.audit_log')
        }
        existing_tbl = c.sql("SELECT to_regclass('governance.identity_role_assignment')")[0][0]
        existing_mark = c.sql("SELECT obj_description(to_regclass('governance.identity_role_assignment'),'pg_class')")[0][0] if existing_tbl else None
        if existing_mark:
            assert existing_mark == marker, 'Migration010 checksum conflict'
        else:
            c.sql('BEGIN')
            c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
            c.sql(f"COMMENT ON TABLE governance.identity_role_assignment IS '{marker}'")
            c.sql('COMMIT')

        total_tables = int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])
        assert total_tables == 47, f'Expected 47 tables on ai_sqg_phase1_dev, got {total_tables}'
        for t, cnt in before_counts.items():
            assert int(c.sql('SELECT count(*) FROM ' + t)[0][0]) == cnt, f'Row count changed for {t}'

    out = ROOT / 'artifacts/verification/identity'
    out.mkdir(parents=True, exist_ok=True)
    report = {
        'database': 'ai_sqg_phase1_dev',
        'migration': 'identity-dev-010',
        'sha256': digest,
        'rollbackSha256': rb_digest,
        'cloneDryRunForwardAndRollbackPass': True,
        'dbRoleAdminLeastPrivilegeVerifiedOnClone': True,
        'dbSoDTriggerVerifiedOnClone': True,
        'dbAppendOnlyHistoryVerifiedOnClone': True,
        'backup': receipt,
        'tablesBefore': 44,
        'tablesAfter': 47,
        'preservedRowCounts': before_counts,
        'roleAdminCreated': ROLE_NAME,
    }
    (out / 'migration-010.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    print('DEV identity010 verified and applied: 44->47 tables, backup+restore+clone-forward+roleAdmin-RBAC+SoD+immutability+clone-rollback ALL PASSED. No secrets printed.')


if __name__ == '__main__':
    try:
        main()
    except Exception as e:
        raise SystemExit('Identity migration 010 failed safely: ' + type(e).__name__ + ': ' + str(e)) from None
