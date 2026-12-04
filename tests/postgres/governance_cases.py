"""Positive/negative/concurrent probes with synthetic fixtures; no human identity claims."""
from concurrent.futures import ThreadPoolExecutor
import threading
import time
import uuid


def run_cases(v):
    new=lambda: str(uuid.uuid4())
    p=v.ids['p']; q=v.literal; ins=v.insert

    def risk_sql(expiry=None):
        risk,proof=new(),new()
        if expiry is None:
            with v.Connection(v.db) as c:
                expiry=c.sql("SELECT (clock_timestamp()+interval '1 day')::text")[0][0]
        sql=v.approval(proof,'RiskAcceptance',risk)+ins('governance.risk_acceptance',id=risk,
            finding_id=v.ids['finding'],**v.scope(),approval_id=proof,reason='Synthetic risk only',
            compensating_controls='Synthetic supervision',re_review_condition='Source or policy change',
            expires_at=expiry,snapshot_digest=v.h)
        return risk,sql

    def release_sql(risk=None, gates=None, digest=None, revision=None, actor='test-only-final-reviewer'):
        decision,proof=new(),new()
        gates=[v.ids[k] for k in ('g1','g2','g3')] if gates is None else gates
        scope=v.scope()
        if digest is not None:scope['design_digest']=digest
        if revision is not None:scope['revision_id']=revision
        sql=v.approval(proof,'FinalRelease',decision,revision=scope['revision_id']).replace("'test-only-reviewer'",q(actor))
        if digest is not None:
            # Only the approval's scope digest changes; snapshot digest stays synthetic h.
            sql=sql.replace(q(v.h)+','+q(scope['revision_id']),q(digest)+','+q(scope['revision_id']))
        sql+=ins('governance.final_release_decision',id=decision,**scope,approval_id=proof,
            decided_at='2026-12-01T00:10:00Z',snapshot_digest=v.h)
        for gate in gates:
            sql+=ins('governance.release_gate',project_id=p,id=new(),decision_id=decision,approval_id=gate)
            sql+=ins('governance.approval_prerequisite',project_id=p,id=new(),approval_id=proof,prerequisite_id=gate)
        if risk:
            sql+=ins('governance.release_risk',project_id=p,id=new(),decision_id=decision,
                risk_acceptance_id=risk,finding_id=v.ids['finding'])
        return decision,sql

    def commit(sql):
        with v.Connection(v.db,'ai_sqg_test_client') as c:
            c.sql('BEGIN;'+sql+'SET CONSTRAINTS ALL IMMEDIATE;COMMIT;')

    def revoked(risk):
        return ins('governance.audit_log',project_id=p,id=new(),actor_subject_id='test-only-risk-authority',
            action='RiskAcceptanceRevoked',target_id=risk,after_digest=v.h,correlation_id=new(),
            recorded_at='2026-12-01T00:11:00Z')

    def effective_query(decision, revision=None):
        values=(p,decision,v.ids['design'],v.ids['baseline'],v.h,revision or v.ids['rev'])
        return 'SELECT governance.release_is_effective('+','.join(q(x) for x in values)+')'

    def effective(decision, revision=None):
        with v.Connection(v.db,'ai_sqg_test_client') as c:
            return c.sql(effective_query(decision,revision))[0][0]=='t'

    def forged_context():
        with v.Connection(v.db,'ai_sqg_test_client') as c:
            c.sql('SET app.project_id='+q(v.ids['p2'])+';SET app.subject_id='+q('db:ai_sqg_dev_admin'))
            assert c.sql('SELECT id FROM catalog.project')==[[p]]
        return 'Caller-set project/subject context cannot change authenticated DB membership.'

    v.check('RLS ignores forged project and subject context',forged_context)
    v.check('Writer cannot grant itself project membership',lambda:v.transaction(ins('governance.project_membership',project_id=p,id=new(),subject_id='db:ai_sqg_test_client',role='Forged'),expected='42501'))
    v.check('Writer cannot insert another project repository',lambda:v.transaction(ins('catalog.repository',project_id=v.ids['p2'],id=new(),name='Unauthorized',remote_uri='urn:synthetic'),expected='42501'))
    v.check('Gate3 accepts exact Gate2 prerequisite',lambda:v.transaction(v.running_run(new(),new(),'Gate3',v.ids['g2'])))
    v.check('Gate2 rejects Gate3 prerequisite',lambda:v.transaction(v.running_run(new(),new(),'Gate2',v.ids['g3']),expected='P0001'))
    v.check('Gate2 rejects frozen design digest mismatch',lambda:v.transaction(v.running_run(new(),new()).replace(q(v.h)+','+q(v.ids['rev']),q('c'*64)+','+q(v.ids['rev'])),expected='P0001'))

    revision=new()
    with v.Connection(v.db) as c:
        c.sql(ins('catalog.revision',project_id=p,id=revision,repository_id=v.ids['repo'],commit_sha='c'*40,captured_at='2026-12-01T00:00:00Z'))
    v.check('Gate3 rejects different Commit',lambda:v.transaction(v.running_run(new(),new(),'Gate3',v.ids['g2']).replace(q(v.ids['rev']),q(revision)),expected='P0001'))
    v.check('Gate approval rejects missing completed run',lambda:v.transaction(v.approval(new(),'Gate2',new()),expected='P0001'))
    bad_risk,bad_sql=risk_sql()
    v.check('Risk acceptance rejects a finding from another Commit',lambda:v.transaction(bad_sql.replace(q(v.ids['rev']),q(revision)),expected='P0001'))

    risk,sql=risk_sql();commit(sql)
    decision,sql=release_sql(risk)
    def valid_release():
        commit(sql)
        assert effective(decision)
        return 'Three exact Gates, independent synthetic final actor and effective risk accepted.'
    v.check('Exact Gate chain and valid risk permit synthetic final evidence',valid_release)
    v.check('Final evidence cannot be consumed for another Commit',lambda:assert_false(effective(decision,revision)))
    v.check('Final decision rejects missing Gate2',lambda:v.transaction(release_sql(risk,[v.ids['g1'],v.ids['g3']])[1],expected='P0001'))
    v.check('Final decision rejects design digest mismatch',lambda:v.transaction(release_sql(risk,digest='c'*64)[1],expected='P0001'))
    v.check('Final decision rejects different Commit',lambda:v.transaction(release_sql(risk,revision=revision)[1],expected='P0001'))
    v.check('Final decision rejects Gate approver reuse',lambda:v.transaction(release_sql(risk,actor='test-only-reviewer')[1],expected='P0001'))
    v.check('Rejected human decision cannot release',lambda:v.transaction(release_sql(risk)[1].replace("'Approved'","'Rejected'"),expected='P0001'))

    with v.Connection(v.db) as c:
        past=c.sql("SELECT (clock_timestamp()-interval '1 second')::text")[0][0]
    expired,sql=risk_sql(past);commit(sql)  # Valid historical chronology, expired at use.
    v.check('Historical expired risk cannot authorize a new release',lambda:v.transaction(release_sql(expired)[1],expected='P0001'))
    def stale_snapshot():
        assert effective(decision), 'Precondition: this evidence is otherwise valid and not revoked'
        with v.Connection(v.db,'ai_sqg_test_client') as c:
            c.sql('BEGIN ISOLATION LEVEL REPEATABLE READ')
            try:
                assert c.sql(effective_query(decision))==[['f']]
            finally:c.sql('ROLLBACK')
        return 'Stale isolation cannot return effective release evidence.'
    v.check('Evidence consumption rejects stale isolation snapshots',stale_snapshot)
    commit(revoked(risk))
    v.check('Revoked risk cannot authorize a new release',lambda:v.transaction(release_sql(risk)[1],expected='P0001'))
    v.check('Previously recorded evidence becomes ineffective after revocation',lambda:assert_false(effective(decision)))

    with v.Connection(v.db) as c:
        soon=c.sql("SELECT (clock_timestamp()+interval '2 seconds')::text")[0][0]
    short,sql=risk_sql(soon);commit(sql)
    expiring,sql=release_sql(short)
    def expires_on_use():
        commit(sql)
        assert effective(expiring)
        time.sleep(2.2)
        assert not effective(expiring)
        return 'Stored final evidence rechecked against server clock; expiration rejected.'
    v.check('Final evidence rechecks expiry when consumed',expires_on_use)

    def concurrent_revocation():
        r,sql=risk_sql();commit(sql)
        _,release=release_sql(r)
        locked=threading.Event()
        def revoker():
            with v.Connection(v.db,'ai_sqg_test_client') as c:
                c.sql('BEGIN;'+revoked(r));locked.set();time.sleep(.4);c.sql('COMMIT')
            return 'revoked'
        def releaser():
            assert locked.wait(10)
            with v.Connection(v.db,'ai_sqg_test_client') as c:
                try:c.sql('BEGIN;'+release+'SET CONSTRAINTS ALL IMMEDIATE;COMMIT;');return 'unexpected release'
                except v.DbError as ex:c.sql('ROLLBACK');return ex.state
        with ThreadPoolExecutor(max_workers=2) as pool:
            a=pool.submit(revoker);b=pool.submit(releaser)
            results=[a.result(15),b.result(15)]
        assert results==['revoked','P0001'],results
        return 'Two independent sessions: committed revocation wins, waiting release rejected.'
    v.check('Concurrent risk revocation versus final release',concurrent_revocation)

    def concurrent_gate():
        case,run,proof=new(),new(),new()
        with v.Connection(v.db) as c:c.sql(v.running_run(case,run))
        locked=threading.Event()
        def completer():
            with v.Connection(v.db,'ai_sqg_test_client') as c:
                c.sql('BEGIN;'+v.finish(run));locked.set();time.sleep(.3);c.sql('COMMIT')
            return 'completed'
        def approver():
            assert locked.wait(10)
            sql=v.approval(proof,'Gate2',run)+ins('governance.approval_prerequisite',project_id=p,id=new(),approval_id=proof,prerequisite_id=v.ids['g1'])
            with v.Connection(v.db,'ai_sqg_test_client') as c:
                try:c.sql('BEGIN;'+sql+'SET CONSTRAINTS ALL IMMEDIATE;COMMIT');return 'unexpected approval'
                except v.DbError as ex:c.sql('ROLLBACK');return ex.state
        with ThreadPoolExecutor(max_workers=2) as pool:
            a=pool.submit(completer);b=pool.submit(approver);results=[a.result(15),b.result(15)]
        assert results==['completed','P0001'],results
        return 'Uncommitted completion cannot be used as prior approval evidence.'
    v.check('Concurrent unfinished run cannot receive Gate approval',concurrent_gate)

    def concurrent_project_reads():
        barrier=threading.Barrier(2)
        def reader(project):
            with v.Connection(v.db,'ai_sqg_test_client') as c:
                barrier.wait(10)
                return c.sql('SELECT id FROM catalog.project WHERE id='+q(project))
        with ThreadPoolExecutor(max_workers=2) as pool:
            a=pool.submit(reader,p);b=pool.submit(reader,v.ids['p2'])
            assert a.result(15)==[[p]] and b.result(15)==[]
        return 'Concurrent authorized/unauthorized reads remain isolated.'
    v.check('Concurrent cross-project reads preserve isolation',concurrent_project_reads)

    def concurrent_final():
        r,sql=risk_sql();commit(sql)
        d,sql=release_sql(r)
        locked=threading.Event()
        def first():
            with v.Connection(v.db,'ai_sqg_test_client') as c:
                c.sql('BEGIN;'+sql+'SET CONSTRAINTS ALL IMMEDIATE;')
                locked.set();time.sleep(.3);c.sql('COMMIT')
            return 'committed'
        def second():
            assert locked.wait(10)
            with v.Connection(v.db,'ai_sqg_test_client') as c:
                try:c.sql('BEGIN;'+sql+'SET CONSTRAINTS ALL IMMEDIATE;COMMIT');return 'unexpected duplicate'
                except v.DbError as ex:c.sql('ROLLBACK');return ex.state
        with ThreadPoolExecutor(max_workers=2) as pool:
            a=pool.submit(first);b=pool.submit(second)
            results=[a.result(15),b.result(15)]
        assert results==['committed','23505'] and effective(d),results
        return 'Exactly one immutable final snapshot committed; duplicate rejected.'
    v.check('Concurrent final decisions cannot overwrite history',concurrent_final)

    # No test fixture can establish real human authentication or company RACI approval.
    for area,reason in (
        ('Cross-project real-user authorization','Shared application login has no verified human-to-project mapping; application remains denied.'),
        ('Gate human authority integration','No trusted issuer/OIDC/RBAC implementation; synthetic SQL subject strings are not human authorization.'),
        ('Final release human authority and unresolved finding completeness','DenyAll Host; authoritative unresolved-finding set, snapshot canonicalization and D-01/D-05 policy integration absent.'),
        ('Risk revocation authority and re-review conditions','Revocation event authority, business re-review evaluation and production evidence consumer require Phase1 and approved policy.')):
        v.report['results'].append({'name':area,'status':'BLOCKED','details':reason})
        print('BLOCKED '+area)


def assert_false(value):
    assert value is False
    return 'Evidence is ineffective; historical snapshot was retained.'
