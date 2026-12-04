"""DEV-only forward migration, protected backup/isolated restore before any DDL."""
import runpy,json,hashlib
from postgres_dev import ROOT,Connection
def main():
    previous=runpy.run_path(str(ROOT/'scripts/phase1-dev.py'),run_name='tools')
    assert previous['verify']()
    sql=(ROOT/'database/wizard-dev-005.sql').read_text('utf-8');digest=hashlib.sha256(sql.encode()).hexdigest()
    receipt=previous['backup']('before-wizard005')
    with Connection('ai_sqg_phase1_dev') as c:
        mark=c.sql("SELECT col_description('design.design_baseline'::regclass,attnum) FROM pg_attribute WHERE attrelid='design.design_baseline'::regclass AND attname='baseline_kind'")
        if mark:
            assert mark==[['AI-SQG DEV wizard005 '+digest]],'Migration checksum conflict'
        else:
            c.sql('BEGIN');c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql.replace('BEGIN;','',1).rsplit('COMMIT;',1)[0])
            c.sql("COMMENT ON COLUMN design.design_baseline.baseline_kind IS 'AI-SQG DEV wizard005 "+digest+"'");c.sql('COMMIT')
        assert c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")==[['44']]
        sql6=(ROOT/'database/wizard-dev-006.sql').read_text('utf-8');digest6=hashlib.sha256(sql6.encode()).hexdigest()
        marker6='AI-SQG DEV wizard006 '+digest6
        existing=c.sql("SELECT col_description('reviews.review_case'::regclass,attnum) FROM pg_attribute WHERE attrelid='reviews.review_case'::regclass AND attname='wizard_step'")[0][0]
        if existing:assert existing==marker6,'Migration006 checksum conflict'
        else:
            c.sql('BEGIN');c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql6.replace('BEGIN;','',1).rsplit('COMMIT;',1)[0])
            c.sql("COMMENT ON COLUMN reviews.review_case.wizard_step IS '"+marker6+"'");c.sql('COMMIT')
        sql7=(ROOT/'database/wizard-dev-007.sql').read_text('utf-8');digest7=hashlib.sha256(sql7.encode()).hexdigest()
        marker7='AI-SQG DEV wizard007 '+digest7
        existing7=c.sql("SELECT obj_description(to_regclass('design.engineer_version_once'),'pg_class')")[0][0]
        if existing7:assert existing7==marker7,'Migration007 checksum conflict'
        else:
            c.sql('BEGIN');c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql7.replace('BEGIN;','',1).rsplit('COMMIT;',1)[0])
            c.sql("COMMENT ON INDEX design.engineer_version_once IS '"+marker7+"'");c.sql('COMMIT')
        sql8=(ROOT/'database/wizard-dev-008.sql').read_text('utf-8');digest8=hashlib.sha256(sql8.encode()).hexdigest()
        marker8='AI-SQG DEV wizard008 '+digest8
        existing8=c.sql("SELECT col_description('design.design_baseline'::regclass,attnum) FROM pg_attribute WHERE attrelid='design.design_baseline'::regclass AND attname='confirmed_at'")[0][0]
        if existing8:assert existing8==marker8 or existing8.startswith(marker8+'|009 '),'Migration008 checksum conflict'
        else:
            c.sql('BEGIN');c.sql('SET LOCAL ROLE ai_sqg_owner')
            c.sql(sql8.replace('BEGIN;','',1).rsplit('COMMIT;',1)[0])
            c.sql("COMMENT ON COLUMN design.design_baseline.confirmed_at IS '"+marker8+"'");c.sql('COMMIT')
        sql9=(ROOT/'database/wizard-dev-009.sql').read_text('utf-8');digest9=hashlib.sha256(sql9.encode()).hexdigest();marker9=marker8+'|009 '+digest9
        existing9=c.sql("SELECT col_description('design.design_baseline'::regclass,attnum) FROM pg_attribute WHERE attrelid='design.design_baseline'::regclass AND attname='confirmed_at'")[0][0]
        if existing9==marker8:
            c.sql('BEGIN');c.sql('SET LOCAL ROLE ai_sqg_owner');c.sql(sql9.replace('BEGIN;','',1).rsplit('COMMIT;',1)[0])
            c.sql("COMMENT ON COLUMN design.design_baseline.confirmed_at IS '"+marker9+"'");c.sql('COMMIT')
        else:assert existing9==marker9,'Migration009 checksum conflict'
    out=ROOT/'artifacts/verification/wizard';out.mkdir(parents=True,exist_ok=True)
    (out/'migration.json').write_text(json.dumps({'database':'ai_sqg_phase1_dev','migration':'005 through 009','sha256':digest,'sha256_006':digest6,'sha256_007':digest7,'sha256_008':digest8,'sha256_009':digest9,'backup':receipt,'tables':44,'policies':'D-01 through D-06 pending'},indent=2),encoding='utf-8')
    print('DEV wizard005 through 009 verified; 44 tables; protected backup and isolated restore passed. No credentials printed.')
if __name__=='__main__':
    try:main()
    except Exception as e:raise SystemExit('Wizard migration failed safely: '+type(e).__name__+'. No secrets or SQL parameters printed.') from None
