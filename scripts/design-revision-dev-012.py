"""DEV-only forward migration 012: protected backup, isolated restore dry-run & rollback proof, then controlled apply."""
import json
import runpy
from postgres_dev import ROOT, Connection


def main():
    sql = (ROOT / 'database/design-revision-dev-012.sql').read_text('utf-8')
    rb_sql = (ROOT / 'database/design-revision-dev-012-rollback.sql').read_text('utf-8')
    phase1 = runpy.run_path(str(ROOT / 'scripts/phase1-dev.py'), run_name='tools')
    receipt = phase1['backup']('pre-design-revision-012')
    assert receipt['restorePass'], f'Pre-migration backup/restore failed: {receipt}'
    clone = receipt['restoreDatabase']
    print(f'Backup OK; dry-run on disposable clone {clone}...')
    try:
        with Connection(clone) as c:
            assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0]) == 40
            # Forward on clone
            c.sql('BEGIN')
            c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
            c.sql('COMMIT')
            fn_after = c.sql("SELECT pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure)")[0][0]
            assert 'DesignNewRevision012' in fn_after
            # Rollback proof on clone
            c.sql('BEGIN')
            c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(rb_sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
            c.sql('COMMIT')
            fn_rb = c.sql("SELECT pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure)")[0][0]
            assert 'DesignNewRevision012' not in fn_rb
            assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0]) == 40
        print('PASS Clone forward + rollback proof verified (40/40 RLS tables intact).')
    finally:
        with Connection('postgres') as c:
            c.sql(f"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname='{clone}' AND pid<>pg_backend_pid()")
            c.sql(f'DROP DATABASE IF EXISTS {clone}')

    # Controlled apply to ai_sqg_phase1_dev
    with Connection('ai_sqg_phase1_dev') as c:
        c.sql('BEGIN')
        c.sql('SET LOCAL ROLE ai_sqg_owner')
        c.sql(sql.replace('BEGIN;', '', 1).rsplit('COMMIT;', 1)[0])
        c.sql('COMMIT')
        fn_live = c.sql("SELECT pg_get_functiondef('reviews.phase1_case_transition()'::regprocedure)")[0][0]
        assert 'DesignNewRevision012' in fn_live
        assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0]) == 40
    print(json.dumps({'migration': 'design-revision-dev-012', 'status': 'applied', 'rlsTables': 40}, indent=2))


if __name__ == '__main__':
    main()
