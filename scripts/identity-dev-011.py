"""DEV-only forward migration 011: protected backup, isolated restore + live RLS/isolation/self-review dry-run & rollback proof, then controlled apply."""
import hashlib
import json
import runpy
import uuid
from postgres_dev import ROOT, SECRET, Connection, dpapi

PROFILE = SECRET / 'phase1-logins.dpapi'


def load_p1_logins():
    return json.loads(dpapi(PROFILE.read_bytes(), decrypt=True))


def dry_run_on_clone(restore_db: str, sql: str, rb_sql: str, logins: dict):
    with Connection(restore_db) as c:
        before_tables = int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])
        assert before_tables == 47, f'Expected 47 baseline tables on clone, got {before_tables}'
        before_rls = int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0])
        assert before_rls == 40, f'Expected 40 RLS tables on clone, got {before_rls}'
        before_projects = int(c.sql("SELECT count(*) FROM catalog.project")[0][0])

        # Apply forward 011 on clone
        c.sql('BEGIN')
        c.sql('SET LOCAL ROLE ai_sqg_owner')
        c.sql(sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
        c.sql('COMMIT')
        c.sql(f'GRANT CONNECT ON DATABASE {restore_db} TO ai_sqg_p1_engineer, ai_sqg_p1_observer, ai_sqg_p1_reviewer, ai_sqg_p1_acceptance, ai_sqg_p1_release')

        assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0]) == 40
        assert int(c.sql("SELECT count(*) FROM catalog.project")[0][0]) == before_projects

        # Seed synthetic verified users & roles on clone ONLY
        emp_a = 'csit:rls-clone-emp-a'
        emp_b = 'csit:rls-clone-emp-b'
        rev_c = 'csit:rls-clone-rev-c'
        adm_d = 'csit:rls-clone-adm-d'
        for sub, acct, name in [
            (emp_a, 'empa@example.invalid', 'Emp A'),
            (emp_b, 'empb@example.invalid', 'Emp B'),
            (rev_c, 'revc@example.invalid', 'Rev C'),
            (adm_d, 'admd@example.invalid', 'Adm D'),
        ]:
            c.sql(
                "INSERT INTO governance.verified_identity(subject_id,issuer,account,display_name) "
                f"VALUES('{sub}','https://identity.example.invalid:7443/','{acct}','{name}') ON CONFLICT DO NOTHING"
            )
        c.sql(
            f"INSERT INTO governance.identity_role_assignment(id,subject_id,account,display_name,role,assigned_by_subject,assigned_by_account,reason) "
            f"VALUES('{uuid.uuid4()}'::uuid,'{rev_c}','revc@example.invalid','Rev C','QualityReviewer','{adm_d}','admd','clone test')"
        )
        c.sql(
            f"INSERT INTO governance.identity_role_assignment(id,subject_id,account,display_name,role,assigned_by_subject,assigned_by_account,reason) "
            f"VALUES('{uuid.uuid4()}'::uuid,'{adm_d}','admd@example.invalid','Adm D','RoleAdmin','{adm_d}','admd','clone test')"
        )
        # Also grant QualityReviewer to emp_a to prove self-review is STILL blocked at RLS!
        c.sql(
            f"INSERT INTO governance.identity_role_assignment(id,subject_id,account,display_name,role,assigned_by_subject,assigned_by_account,reason) "
            f"VALUES('{uuid.uuid4()}'::uuid,'{emp_a}','empa@example.invalid','Emp A','QualityReviewer','{adm_d}','admd','self-review guard test')"
        )

    eng = logins['dev-engineer']
    obs = logins['dev-observer']
    rev = logins['dev-reviewer']

    # 1) Emp A creates project & intake as ai_sqg_p1_engineer + verified_subject=emp_a
    intake_a = str(uuid.uuid4())
    case_a = str(uuid.uuid4())
    with Connection(restore_db, role=eng['Role'], password_override=eng['Password']) as c:
        c.sql('BEGIN')
        c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp_a}',true)")
        proj_a = c.sql("SELECT catalog.create_dev_project('Clone RLS Emp A Case')::text")[0][0]
        c.sql(f"INSERT INTO design.requirement_intake(project_id,id,text,submitted_by,created_at) VALUES('{proj_a}'::uuid,'{intake_a}'::uuid,'Emp A secret req','{emp_a}',clock_timestamp())")
        c.sql(f"INSERT INTO reviews.review_case(project_id,id,intake_id,gate,state) VALUES('{proj_a}'::uuid,'{case_a}'::uuid,'{intake_a}'::uuid,'Gate1','Draft')")
        c.sql('COMMIT')

    # 2) Emp A CAN immediately read proj_a as ai_sqg_p1_observer + verified_subject=emp_a
    with Connection(restore_db, role=obs['Role'], password_override=obs['Password']) as c:
        c.sql('BEGIN')
        c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp_a}',true)")
        rows = c.sql(f"SELECT id::text, name FROM catalog.project WHERE id='{proj_a}'::uuid")
        assert rows == [[proj_a, 'Clone RLS Emp A Case']], f'Creator failed to read own project: {rows}'
        assert len(c.sql(f"SELECT id FROM reviews.review_case WHERE project_id='{proj_a}'::uuid AND intake_id='{intake_a}'::uuid")) == 1
        c.sql('COMMIT')

    # 3) Legacy ai_sqg_p1_observer (NO verified_subject) CANNOT read proj_a
    with Connection(restore_db, role=obs['Role'], password_override=obs['Password']) as c:
        rows = c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid")
        assert rows == [], f'SECURITY FAILURE: legacy observer read Emp A project: {rows}'

    # 4) Emp B (unauthorized employee) CANNOT read (observer) OR write (engineer) proj_a
    for login_info in (obs, eng):
        with Connection(restore_db, role=login_info['Role'], password_override=login_info['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp_b}',true)")
            rows = c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid")
            assert rows == [], f'SECURITY FAILURE: Emp B accessed Emp A project via {login_info["Role"]}'
            c.sql('COMMIT')

    # 5) Admin (RoleAdmin only, no review roles) CANNOT read or write proj_a
    for login_info in (obs, eng):
        with Connection(restore_db, role=login_info['Role'], password_override=login_info['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{adm_d}',true)")
            rows = c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid")
            assert rows == [], f'SECURITY FAILURE: RoleAdmin accessed Emp A project via {login_info["Role"]}'
            c.sql('COMMIT')

    # 6) QualityReviewer (Rev C) CANNOT peek at Emp A Draft BEFORE submission
    for login_info in (obs, rev, eng):
        with Connection(restore_db, role=login_info['Role'], password_override=login_info['Password']) as c:
            c.sql('BEGIN')
            c.sql(f"SELECT set_config('ai_sqg.verified_subject','{rev_c}',true)")
            rows = c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid")
            assert rows == [], f'SECURITY FAILURE: Reviewer peeked at Draft via {login_info["Role"]}'
            c.sql('COMMIT')

    # 7) Emp A creates Gate2 review case -> Rev C CAN read & review, CANNOT mutate as engineer; Emp A CANNOT self-review as ai_sqg_p1_reviewer!
    gate2_case = str(uuid.uuid4())
    with Connection(restore_db, role=eng['Role'], password_override=eng['Password']) as c:
        c.sql('BEGIN')
        c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp_a}',true)")
        c.sql(f"INSERT INTO reviews.review_case(project_id,id,intake_id,gate,state) VALUES('{proj_a}'::uuid,'{gate2_case}'::uuid,'{intake_a}'::uuid,'Gate2','Draft')")
        c.sql('COMMIT')

    with Connection(restore_db, role=rev['Role'], password_override=rev['Password']) as c:
        c.sql('BEGIN')
        c.sql(f"SELECT set_config('ai_sqg.verified_subject','{rev_c}',true)")
        assert len(c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid")) == 1, 'Authorized reviewer should read Gate2 project'
        c.sql('COMMIT')

    with Connection(restore_db, role=obs['Role'], password_override=obs['Password']) as c:
        c.sql('BEGIN')
        c.sql(f"SELECT set_config('ai_sqg.verified_subject','{rev_c}',true)")
        assert len(c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid")) == 1, 'Authorized reviewer should read Gate2 project via observer role'
        c.sql('COMMIT')

    with Connection(restore_db, role=eng['Role'], password_override=eng['Password']) as c:
        c.sql('BEGIN')
        c.sql(f"SELECT set_config('ai_sqg.verified_subject','{rev_c}',true)")
        assert c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid") == [], 'SECURITY FAILURE: Reviewer accessed project as engineer'
        c.sql('COMMIT')

    with Connection(restore_db, role=rev['Role'], password_override=rev['Password']) as c:
        c.sql('BEGIN')
        c.sql(f"SELECT set_config('ai_sqg.verified_subject','{emp_a}',true)")
        assert c.sql(f"SELECT id FROM catalog.project WHERE id='{proj_a}'::uuid") == [], 'SECURITY FAILURE: Author accessed own project as ai_sqg_p1_reviewer (self-review!)'
        c.sql('COMMIT')

    # 8) Rollback 011 on clone and verify clean restoration
    with Connection(restore_db) as c:
        c.sql('BEGIN')
        c.sql('SET LOCAL ROLE ai_sqg_owner')
        c.sql(rb_sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
        c.sql('COMMIT')
        assert int(c.sql("SELECT count(*) FROM governance.project_membership WHERE role='ProjectOwner'")[0][0]) == 0
        assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0]) == 40


def main():
    previous = runpy.run_path(str(ROOT / 'scripts/phase1-dev.py'), run_name='tools')
    assert previous['verify']()
    logins = load_p1_logins()

    sql = (ROOT / 'database/identity-dev-011.sql').read_text('utf-8')
    rb_sql = (ROOT / 'database/identity-dev-011-rollback.sql').read_text('utf-8')
    digest = hashlib.sha256(sql.replace('\r\n', '\n').encode('utf-8')).hexdigest()
    rb_digest = hashlib.sha256(rb_sql.replace('\r\n', '\n').encode('utf-8')).hexdigest()
    marker = 'AI-SQG DEV identity011 ' + digest

    receipt = previous['backup']('before-identity011')
    assert receipt['restorePass']
    restore_db = receipt['restoreDatabase']

    try:
        dry_run_on_clone(restore_db, sql, rb_sql, logins)
    finally:
        with Connection() as c:
            c.sql('DROP DATABASE IF EXISTS ' + restore_db)

    with Connection('ai_sqg_phase1_dev') as c:
        before_counts = {
            t: int(c.sql('SELECT count(*) FROM ' + t)[0][0])
            for t in ('catalog.project', 'design.requirement_intake', 'design.design_version', 'design.design_baseline', 'governance.approval', 'governance.audit_log')
        }
        existing_mark = c.sql("SELECT obj_description(to_regclass('governance.project_membership'),'pg_class')")[0][0]
        if existing_mark:
            assert existing_mark == marker, 'Migration011 checksum conflict'
        else:
            c.sql('BEGIN')
            c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
            c.sql(f"COMMENT ON TABLE governance.project_membership IS '{marker}'")
            c.sql('COMMIT')

        assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0]) == 40
        for t, cnt in before_counts.items():
            assert int(c.sql('SELECT count(*) FROM ' + t)[0][0]) == cnt, f'Row count changed for {t}'
        backfilled = c.sql("SELECT project_id::text, subject_id, role FROM governance.project_membership WHERE role='ProjectOwner' ORDER BY subject_id, project_id")

    out = ROOT / 'artifacts/verification/identity'
    out.mkdir(parents=True, exist_ok=True)
    report = {
        'database': 'ai_sqg_phase1_dev',
        'migration': 'identity-dev-011',
        'sha256': digest,
        'rollbackSha256': rb_digest,
        'cloneDryRunForwardRlsAndRollbackPass': True,
        'rlsTablesPreserved': 40,
        'backfilledCsitOwners': backfilled,
        'backup': receipt,
        'preservedRowCounts': before_counts,
    }
    (out / 'migration-011.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    print(f'DEV identity011 verified and applied: 40 RLS tables intact, {len(backfilled)} csit:* projects backfilled, clone forward+RLS+self-review+rollback ALL PASSED.')


if __name__ == '__main__':
    try:
        main()
    except Exception as e:
        raise SystemExit('Identity migration 011 failed safely: ' + type(e).__name__ + ': ' + str(e)) from None
