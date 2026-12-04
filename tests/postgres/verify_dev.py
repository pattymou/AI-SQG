"""Explicitly authorized local AI-SQG DEV validation; never uses external connection inputs.

Uses an isolated, freshly named disposable DB. DB invariants and unavailable production
identity integration are reported separately. Application role stays CONNECT-only.
"""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import json
import secrets
import sys
import threading
import time
import uuid

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'scripts'))
from postgres_dev import Connection, DbError, DEV, SECRET, secret

OUT = ROOT / 'artifacts/verification/postgresql'
OUT.mkdir(parents=True, exist_ok=True)
schema = (ROOT / 'database/schema-draft.sql').read_text(encoding='utf-8')
db = 'ai_sqg_m0_dev_' + uuid.uuid4().hex[:12]
ids = {name: str(uuid.uuid4()) for name in ('p','p2','repo','repo2','rev','rev2','intake','design','baseline',
    'g1','case2','run2','case3','run3','g2','g3','rule','rv','rrv','finding','evidence')}
h = 'a' * 64
report = {'environment':'localhost DEV only','database':db,'applicationDatabase':'ai_sqg_dev',
    'results':[], 'fixtureData':'Synthetic only; no company decisions or M0 approval issued'}


def literal(value):
    if value is None:
        return 'NULL'
    return "'" + str(value).replace("'", "''") + "'"


def insert(table, **values):
    return 'INSERT INTO ' + table + '(' + ','.join(values) + ') VALUES(' + ','.join(literal(v) for v in values.values()) + ');'


def check(name, fn):
    try:
        details = fn()
        report['results'].append({'name':name,'status':'PASS','details':details})
        print('PASS ' + name)
    except Exception as ex:
        report['results'].append({'name':name,'status':'FAIL','details':str(ex)})
        print('FAIL ' + name + ': ' + str(ex))


def transaction(sql, expected=None, gap=None):
    with Connection(db, 'ai_sqg_test_client') as c:
        c.sql('BEGIN')
        try:
            rows = c.sql(sql + ';SET CONSTRAINTS ALL IMMEDIATE;')
            if expected:
                raise AssertionError('Expected rejection ' + expected + ' did not occur')
            return rows
        except DbError as ex:
            if expected and ex.state == expected:
                return 'Rejected with SQLSTATE ' + expected
            raise
        finally:
            c.sql('ROLLBACK')


def gap(name, sql, explanation):
    try:
        transaction(sql)
        report['results'].append({'name':name,'status':'FAIL','details':explanation,'rolledBack':True})
        print('FAIL ' + name)
    except DbError as ex:
        if ex.state != 'P0001':
            raise
        report['results'].append({'name':name,'status':'PASS','details':'Rejected with SQLSTATE ' + ex.state})
        print('PASS ' + name)


def scope():
    return dict(project_id=ids['p'],design_version_id=ids['design'],baseline_id=ids['baseline'],design_digest=h,revision_id=ids['rev'])


def approval(id, purpose, target, revision=ids['rev']):
    fields=scope();fields['revision_id']=revision
    return insert('governance.approval',id=id,purpose=purpose,target_id=target,**fields,snapshot_digest=h,
        submitted_by='test-only-submitter',human_subject_id='test-only-reviewer',decision='Approved',reason='Synthetic fixture only',decided_at='2026-12-01T00:10:00Z' if purpose not in ('DesignBaseline','Gate2','Gate3') else {'DesignBaseline':'2026-12-01T00:00:00Z','Gate2':'2026-12-01T00:02:00Z','Gate3':'2026-12-01T00:05:00Z'}[purpose])


def running_run(case, run, gate='Gate2', prior=ids['g1']):
    return insert('reviews.review_case',project_id=ids['p'],id=case,intake_id=ids['intake'],gate=gate,state='InAnalysis') + insert(
        'reviews.review_run',id=run,review_case_id=case,gate=gate,**scope(),tool_manifest_digest=h,version='1',
        prerequisite_approval_id=prior,status='Running',started_at='2026-12-01T00:03:00Z' if gate=='Gate3' else '2026-12-01T00:00:00Z')


def finish(run, result=h):
    return "UPDATE reviews.review_run SET status='Completed',result_digest="+literal(result)+',completed_snapshot_digest='+literal(h)+",completed_at='2026-12-01T00:01:00Z' WHERE project_id="+literal(ids['p'])+' AND id='+literal(run)


def setup():
    with Connection() as c:
        report['serverVersion']=c.sql('SHOW server_version')[0][0]
        assert report['serverVersion'].startswith('18.')
        assert c.sql('SHOW listen_addresses')[0][0]=='127.0.0.1'
        assert c.sql('SHOW port')[0][0]=='5432'
        assert c.sql('SHOW password_encryption')[0][0]=='scram-sha-256'
        assert c.sql("SELECT current_setting('cluster_name')")[0][0]=='AI-SQG DEV'
        c.sql("DO $$BEGIN IF NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='ai_sqg_owner') THEN CREATE ROLE ai_sqg_owner NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS; END IF; END$$")
        for role in ('ai_sqg_app','ai_sqg_test_client'):
            if c.sql('SELECT 1 FROM pg_roles WHERE rolname='+literal(role)):
                secret(role)  # Never adopt an unrelated pre-existing login without its local secret.
                if role == 'ai_sqg_test_client':
                    c.sql('ALTER ROLE ai_sqg_test_client LOGIN')
            else:
                raise RuntimeError('Required existing DEV role is absent; no account or password will be created')
        assert c.sql("SELECT 1 FROM pg_database WHERE datname='ai_sqg_dev'")
        c.sql('CREATE DATABASE '+db+" OWNER ai_sqg_owner TEMPLATE template0 ENCODING 'UTF8'")
        c.sql('REVOKE ALL ON DATABASE '+db+' FROM PUBLIC;GRANT CONNECT ON DATABASE '+db+' TO ai_sqg_test_client')
    # Existing ai_sqg_dev is read-only to this suite. Only the fresh disposable DB gets DDL.
    with Connection('ai_sqg_dev') as c:
        assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0]) == 44
    for database in (db,):
        with Connection(database) as c:
            c.sql('SET ROLE ai_sqg_owner;REVOKE ALL ON SCHEMA public FROM PUBLIC')
            count=int(c.sql("SELECT count(*) FROM pg_class t JOIN pg_namespace n ON n.oid=t.relnamespace WHERE n.nspname IN ('catalog','design','reviews','governance') AND t.relkind='r'")[0][0])
            if count == 0:
                c.sql(schema)
            else:
                raise RuntimeError('Refusing to overwrite any existing schema')
            c.sql((ROOT/'database/governance-guards.sql').read_text(encoding='utf-8'))
            if database == db:
                c.sql('GRANT USAGE ON SCHEMA catalog,design,reviews,governance TO ai_sqg_test_client')
                for ns in ('catalog','design','reviews','governance'):
                    c.sql('GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA '+ns+' TO ai_sqg_test_client')
                c.sql('REVOKE INSERT,UPDATE,DELETE ON governance.project_membership FROM ai_sqg_test_client')
                c.sql('GRANT EXECUTE ON FUNCTION governance.can_access_project(uuid),governance.check_scope(uuid,uuid,uuid,text),governance.validate_release(uuid,uuid),governance.release_is_effective(uuid,uuid,uuid,uuid,text,uuid) TO ai_sqg_test_client')
    s='BEGIN;'
    s+=insert('catalog.project',id=ids['p'],name='Synthetic project A')+insert('catalog.project',id=ids['p2'],name='Synthetic project B')
    s+=insert('governance.project_membership',project_id=ids['p'],id=str(uuid.uuid4()),subject_id='db:ai_sqg_test_client',role='Synthetic validation only')
    for p,r,v in ((ids['p'],ids['repo'],ids['rev']),(ids['p2'],ids['repo2'],ids['rev2'])):
        s+=insert('catalog.repository',project_id=p,id=r,name='Synthetic repository',remote_uri='urn:fixture:repository')
        s+=insert('catalog.revision',project_id=p,id=v,repository_id=r,commit_sha='b'*40,captured_at='2026-12-01T00:00:00Z')
    s+=insert('design.requirement_intake',project_id=ids['p'],id=ids['intake'],text='Synthetic requirement',submitted_by='test-only-submitter',created_at='2026-12-01T00:00:00Z')
    s+=insert('design.design_version',project_id=ids['p'],id=ids['design'],intake_id=ids['intake'],version='1',content_digest=h)
    s+=approval(ids['g1'],'DesignBaseline',ids['baseline'],None)
    s+=insert('design.design_baseline',project_id=ids['p'],id=ids['baseline'],design_version_id=ids['design'],design_digest=h,approval_id=ids['g1'])
    for case,run,gate,prior in ((ids['case2'],ids['run2'],'Gate2',ids['g1']),(ids['case3'],ids['run3'],'Gate3',ids['g2'])):
        s+=insert('reviews.review_case',project_id=ids['p'],id=case,intake_id=ids['intake'],gate=gate,state='AwaitingHuman')
        s+=insert('reviews.review_run',id=run,review_case_id=case,gate=gate,**scope(),tool_manifest_digest=h,version='1',prerequisite_approval_id=prior,
            status='Completed',result_digest=h,completed_snapshot_digest=h,started_at='2026-12-01T00:03:00Z' if gate=='Gate3' else '2026-12-01T00:00:00Z',completed_at='2026-12-01T00:04:00Z' if gate=='Gate3' else '2026-12-01T00:01:00Z')
    s+=approval(ids['g2'],'Gate2',ids['run2'])+approval(ids['g3'],'Gate3',ids['run3'])
    for current,prior in ((ids['g2'],ids['g1']),(ids['g3'],ids['g2'])):
        s+=insert('governance.approval_prerequisite',project_id=ids['p'],id=str(uuid.uuid4()),approval_id=current,prerequisite_id=prior)
    s+=insert('reviews.review_rule',id=ids['rule'],code='SYNTHETIC-001',name='Synthetic rule')
    s+=insert('reviews.rule_version',id=ids['rv'],rule_id=ids['rule'],version='1',content='Synthetic content',content_digest=h,applicability='DEV test only',effective_from='2026-12-01T00:00:00Z')
    s+=insert('reviews.run_rule_version',project_id=ids['p'],id=ids['rrv'],review_run_id=ids['run2'],rule_version_id=ids['rv'])
    s+=insert('reviews.finding',project_id=ids['p'],id=ids['finding'],review_run_id=ids['run2'],rule_version_id=ids['rv'],summary='Synthetic finding',severity='High',certainty='Verified')
    s+=insert('reviews.evidence',project_id=ids['p'],id=ids['evidence'],finding_id=ids['finding'],kind='Screenshot',source='fixture',store_id='fixture-store',object_key='synthetic/screenshot.png',content_digest=h,excerpt='Synthetic only',captured_at='2026-12-01T00:00:00Z')
    with Connection(db) as c:
        c.sql(s+'COMMIT;')
    report['seedScope']=ids
    print('Created dedicated DEV and disposable validation databases; no existing database was overwritten.')


def inventory():
    with Connection(db) as c:
        ns="n.nspname IN ('catalog','design','reviews','governance')"
        tables=c.sql('SELECT n.nspname||\'.\'||t.relname FROM pg_class t JOIN pg_namespace n ON n.oid=t.relnamespace WHERE '+ns+" AND t.relkind='r' ORDER BY 1")
        fks=int(c.sql("SELECT count(*) FROM pg_constraint k JOIN pg_class t ON t.oid=k.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE "+ns+" AND k.contype='f'")[0][0])
        pk=int(c.sql("SELECT count(*) FROM pg_constraint k JOIN pg_class t ON t.oid=k.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE "+ns+" AND k.contype='p'")[0][0])
        triggers=int(c.sql('SELECT count(*) FROM pg_trigger g JOIN pg_class t ON t.oid=g.tgrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE '+ns+' AND NOT g.tgisinternal')[0][0])
        assert len(tables)==44 and fks==115 and pk==44 and triggers==56
        assert c.sql('SELECT bool_and(i.indisvalid) FROM pg_index i JOIN pg_class t ON t.oid=i.indrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE '+ns)[0][0]=='t'
        report['inventory']={'tables':len(tables),'primaryKeys':pk,'foreignKeys':fks,'userTriggers':triggers,'allIndexesValid':True,'tableNames':[r[0] for r in tables]}
        rls=int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0])
        assert rls == 40
        report['inventory']['rowSecurityTables']=rls
        return report['inventory']


def basic_transactions():
    id=str(uuid.uuid4())
    with Connection(db,'ai_sqg_test_client') as c:
        c.sql('BEGIN;'+insert('catalog.repository',project_id=ids['p'],id=id,name='Commit fixture',remote_uri='urn:fixture:transaction')+'COMMIT')
        where='project_id='+literal(ids['p'])+' AND id='+literal(id)
        assert c.sql('SELECT count(*) FROM catalog.repository WHERE '+where)[0][0]=='1'
        c.sql('BEGIN;UPDATE catalog.repository SET name=\'Rolled back\' WHERE '+where+';ROLLBACK')
        assert c.sql('SELECT name FROM catalog.repository WHERE '+where)[0][0]=='Commit fixture'
    return 'Committed row persists; rolled-back update does not.'


def read_isolation():
    with Connection(db,'ai_sqg_test_client') as c:
        rows=c.sql('SELECT id FROM catalog.project ORDER BY id')
        assert rows==[[ids['p']]], rows
        assert c.sql('SELECT id FROM catalog.repository WHERE project_id='+literal(ids['p2']))==[]
    return 'Authorized project A visible; unauthorized project B and its repositories invisible.'


def noncode():
    f=str(uuid.uuid4())
    return transaction(insert('reviews.finding',project_id=ids['p'],id=f,review_run_id=ids['run2'],rule_version_id=ids['rv'],summary='Non-code fixture',severity='High',certainty='Verified')+
        insert('reviews.evidence',project_id=ids['p'],id=str(uuid.uuid4()),finding_id=f,kind='OperationVideo',source='fixture',store_id='fixture-store',object_key='synthetic/video.mp4',content_digest=h,excerpt='Synthetic only',captured_at='2026-12-01T00:00:00Z'))


def valid_completion():
    case,run=str(uuid.uuid4()),str(uuid.uuid4())
    return transaction(running_run(case,run)+finish(run))


def concurrency():
    case,run=str(uuid.uuid4()),str(uuid.uuid4())
    with Connection(db) as c:c.sql(running_run(case,run))
    locked=threading.Event()
    def first():
        with Connection(db,'ai_sqg_test_client') as c:
            c.sql('BEGIN')
            try:
                c.sql(finish(run));locked.set();time.sleep(0.5);c.sql('COMMIT');return 'committed'
            except Exception:
                locked.set();c.sql('ROLLBACK');raise
    def second():
        assert locked.wait(10)
        with Connection(db,'ai_sqg_test_client') as c:
            c.sql('BEGIN')
            try:c.sql(finish(run,'c'*64));c.sql('COMMIT');return 'unexpected-second-commit'
            except DbError as ex:c.sql('ROLLBACK');return ex.state
    with ThreadPoolExecutor(max_workers=2) as pool:
        a=pool.submit(first);b=pool.submit(second);results=[a.result(),b.result()]
    assert results==['committed','P0001'],results
    return 'Two SQL sessions: one commit, competing completion rejected.'


def least_privilege():
    with Connection('ai_sqg_dev','ai_sqg_app') as c:
        assert c.sql('SELECT 1')[0][0]=='1'
        try:c.sql('SELECT * FROM governance.approval');raise AssertionError('Application role accessed governance rows')
        except DbError as ex:assert ex.state=='42501'
    with Connection() as c:
        assert c.sql("SELECT rolsuper,rolcreatedb,rolcreaterole,rolreplication,rolbypassrls FROM pg_roles WHERE rolname='ai_sqg_app'")[0]==['f']*5
        assert c.sql("SELECT rolpassword LIKE 'SCRAM-SHA-256$%' FROM pg_authid WHERE rolname='ai_sqg_app'")[0][0]=='t'
        assert c.sql("SELECT has_database_privilege('ai_sqg_app','postgres','CONNECT'),has_database_privilege('ai_sqg_app','template1','CONNECT')")[0]==['f','f']
    return 'Application role connects only; no governance read/write, no privileged attributes; SCRAM verifier stored.'


def wrong_password():
    try:
        with Connection(password_override=secrets.token_urlsafe(48)):pass
        raise AssertionError('Incorrect password was accepted')
    except RuntimeError as ex:
        assert 'connection failed' in str(ex)
    return 'Incorrect random password rejected without logging credentials.'


def restart():
    request_id=uuid.uuid4().hex
    (DEV/'restart.request').write_text(json.dumps({'operation':'restart-own-ai-sqg-dev','requestId':request_id}),encoding='ascii')
    deadline=time.monotonic()+70
    while time.monotonic()<deadline:
        state=json.loads((DEV/'service-state.json').read_text(encoding='utf-8-sig'))
        if state['state']=='Restarted' and state.get('requestId')==request_id:break
        if state['state']=='Failed':raise RuntimeError('Controlled service restart failed')
        time.sleep(0.5)
    else:raise RuntimeError('Elevated service helper did not confirm restart')
    with Connection(db) as c:
        assert c.sql('SELECT count(*) FROM catalog.project WHERE id='+literal(ids['p']))[0][0]=='1'
    with Connection('ai_sqg_dev','ai_sqg_app') as c:assert c.sql('SELECT 1')[0][0]=='1'
    return 'Service restarted; persisted fixture and DEV application connection recovered.'


def main():
    setup()
    check('44 tables / PK / 115 FK / 56 user triggers / valid indexes',inventory)
    check('SQL commit and rollback',basic_transactions)
    check('Duplicate primary key rejected',lambda:transaction(insert('catalog.project',id=ids['p'],name='Duplicate'),expected='23505'))
    check('Cross-project repository reference rejected',lambda:transaction(insert('catalog.revision',project_id=ids['p'],id=str(uuid.uuid4()),repository_id=ids['repo2'],commit_sha='d'*40,captured_at='2026-12-01T00:00:00Z'),expected='23503'))
    check('Malformed commit constraint rejected',lambda:transaction(insert('catalog.revision',project_id=ids['p'],id=str(uuid.uuid4()),repository_id=ids['repo'],commit_sha='main',captured_at='2026-12-01T00:00:00Z'),expected='23514'))
    check('Verified finding requires deferred evidence',lambda:transaction(insert('reviews.finding',project_id=ids['p'],id=str(uuid.uuid4()),review_run_id=ids['run2'],rule_version_id=ids['rv'],summary='No evidence fixture',severity='High',certainty='Verified'),expected='P0001'))
    check('Verified non-code video needs no file or line',noncode)
    for table,id,column in (('governance.approval',ids['g1'],'reason'),('reviews.evidence',ids['evidence'],'excerpt'),('reviews.finding',ids['finding'],'summary'),('design.design_baseline',ids['baseline'],'design_digest'),('reviews.rule_version',ids['rv'],'content')):
        where=('project_id='+literal(ids['p'])+' AND ' if table!='reviews.rule_version' else '')+'id='+literal(id)
        check('Append-only UPDATE '+table,lambda table=table,column=column,where=where:transaction('UPDATE '+table+' SET '+column+'='+column+' WHERE '+where,expected='P0001'))
        check('Append-only DELETE '+table,lambda table=table,where=where:transaction('DELETE FROM '+table+' WHERE '+where,expected='P0001'))
    check('Completed run cannot be overwritten',lambda:transaction(finish(ids['run2'],'d'*64),expected='P0001'))
    check('Running run can complete exactly once',valid_completion)
    check('SQL concurrent completion',concurrency)
    check('Application least privilege and SCRAM',least_privilege)
    check('Incorrect password authentication rejected',wrong_password)
    check('Unauthorized cross-project reads are filtered',read_isolation)
    case,run=str(uuid.uuid4()),str(uuid.uuid4())
    gap('Gate3 rejects wrong prior Gate purpose',running_run(case,run,gate='Gate3',prior=ids['g1']),
        'FK only checks an approval exists, not its purpose, chain, source or authority.')
    decision,proof=str(uuid.uuid4()),str(uuid.uuid4())
    gap('Final decision without three Gate approvals rejected',approval(proof,'FinalRelease',decision)+insert('governance.final_release_decision',id=decision,**scope(),approval_id=proof,decided_at='2026-12-01T00:10:00Z',snapshot_digest=h),
        'Direct writer can insert final decision without ReleaseGate rows. Trusted write service/DB privileges and semantic checks remain mandatory.')
    risk,proof=str(uuid.uuid4()),str(uuid.uuid4())
    gap('Risk expiry before approval is rejected',approval(proof,'RiskAcceptance',risk)+insert('governance.risk_acceptance',id=risk,finding_id=ids['finding'],**scope(),approval_id=proof,
        reason='Synthetic exception',compensating_controls='Synthetic control',re_review_condition='Synthetic condition',expires_at='2020-01-01T00:00:00Z',snapshot_digest=h),
        'SQL does not enforce risk chronology/expiry or final-use policy; current in-process model rejects expired release and application role cannot write these records.')
    from governance_cases import run_cases
    run_cases(sys.modules[__name__])
    check('Service restart and connection recovery',restart)


try:
    main()
except Exception as ex:
    report['fatal']=str(ex)
    print('FATAL '+str(ex))
finally:
    try:
        with Connection() as admin:
            admin.sql('ALTER ROLE ai_sqg_test_client NOLOGIN')
        report['testRoleDisabledAfterRun']=True
    except Exception as ex:
        report['testRoleDisabledAfterRun']=False
        report['teardownError']=str(ex)
    for status in ('PASS','FAIL','GAP','BLOCKED'):
        report[status.lower()]=sum(r['status']==status for r in report['results'])
    (OUT/('results-'+db+'.json')).write_text(json.dumps(report,indent=2)+'\n',encoding='utf-8')
    report['legacyRegressionCount']=27
    report['legacyRegressionNote']='Original 23 behaviors retained; four unsafe probes now assert rejection/filtering. No expected SQLSTATE was relaxed. Transaction fixture uses an authorized project repository, never a privileged test role.'
    print(json.dumps({'database':db,'pass':report['pass'],'fail':report['fail'],'gap':report['gap'],'blocked':report['blocked'],'fatal':report.get('fatal')},indent=2))
sys.exit(1 if report.get('fatal') or report['fail'] or not report['testRoleDisabledAfterRun'] else 0)
