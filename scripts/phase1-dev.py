"""Prepare/backup only AI-SQG Phase1 local DEV; secrets remain DPAPI or process memory.

pg_dump/restore receive PGPASSWORD in their individual child environment, never argv,
global environment, files or logs. Backups are CurrentUser DPAPI encrypted.
"""
from pathlib import Path
import argparse
import ctypes as C
import hashlib
import io
import json
import os
import secrets
import subprocess
import uuid
import zipfile
from postgres_dev import Connection,BIN,ROOT,SECRET,ADMIN,secret,dpapi

DB='ai_sqg_phase1_dev'
PROFILE=SECRET/'phase1-logins.dpapi'
ROLES={f'dev-{label}':f'ai_sqg_p1_{label}' for label in ('engineer','reviewer','observer')}
OUT=ROOT/'artifacts/verification/phase1'
OUT.mkdir(parents=True,exist_ok=True)


def verify():
    with Connection() as c:
        assert c.sql('SHOW cluster_name')==[['AI-SQG DEV']]
        assert c.sql('SHOW listen_addresses')==[['127.0.0.1']]
        assert c.sql('SHOW port')==[['5432']]
        assert c.sql('SHOW log_statement')==[['none']]
        assert c.sql('SHOW log_min_error_statement')==[['panic']]
        assert c.sql('SHOW password_encryption')==[['scram-sha-256']]
        assert c.sql('SHOW server_version')[0][0].startswith('18.')
        return bool(c.sql("SELECT 1 FROM pg_database WHERE datname='"+DB+"' AND pg_get_userbyid(datdba)='ai_sqg_owner'"))


def client(tool,arguments,input=None):
    environment=dict(os.environ)
    environment['PGPASSWORD']=secret(ADMIN)
    try:
        result=subprocess.run([str(BIN/(tool+'.exe')),'-h','127.0.0.1','-p','5432','-U',ADMIN,'-w',*arguments],
            env=environment,input=input,capture_output=True,timeout=90)
        if result.returncode:raise RuntimeError('Controlled backup/restore client failed; secret and database output suppressed')
        return result.stdout
    finally:
        environment.pop('PGPASSWORD',None)


def backup(label):
    assert verify()
    directory=SECRET/'phase1-backups';directory.mkdir(exist_ok=True)
    data=client('pg_dump',['-Fc','-d',DB])
    protected=dpapi(data);path=directory/(label+'-'+uuid.uuid4().hex+'.dump.dpapi');path.write_bytes(protected)
    # Exercise actual restore into a new disposable database, never overwrite any database.
    restore='ai_sqg_phase1_restore_'+uuid.uuid4().hex[:12]
    with Connection() as c:c.sql('CREATE DATABASE '+restore+' OWNER ai_sqg_owner TEMPLATE template0');c.sql('REVOKE ALL ON DATABASE '+restore+' FROM PUBLIC')
    client('pg_restore',['--exit-on-error','--single-transaction','-d',restore],dpapi(path.read_bytes(),decrypt=True))
    with Connection(restore) as c:
        tables=int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])
        restored={}
        if tables==44:
            for table in ('catalog.project','design.requirement_intake','design.design_version','design.design_baseline','governance.approval','governance.audit_log'):
                restored[table]=int(c.sql('SELECT count(*) FROM '+table)[0][0])
    with Connection(DB) as c:
        for table,count in restored.items():assert int(c.sql('SELECT count(*) FROM '+table)[0][0])==count
    result={'backup':str(path.relative_to(ROOT)),'ciphertextSha256':hashlib.sha256(protected).hexdigest(),
            'restoreDatabase':restore,'restorePass':True,'restoredTables':tables,'restoredRowCounts':restored,'offMachineRecoveryTested':False}
    artifacts=SECRET/'phase1-artifacts'
    if artifacts.exists():
        memory=io.BytesIO();entries={}
        with zipfile.ZipFile(memory,'w',zipfile.ZIP_DEFLATED) as archive:
            for item in artifacts.rglob('*'):
                if item.is_symlink() or item.is_junction():raise RuntimeError('Refusing linked artifact backup')
                if item.is_file():
                    name=item.relative_to(artifacts).as_posix();content=item.read_bytes()
                    entries[name]=hashlib.sha256(content).hexdigest();archive.writestr(name,content)
        artifact_backup=path.with_suffix('.artifacts.zip.dpapi');artifact_backup.write_bytes(dpapi(memory.getvalue()))
        with zipfile.ZipFile(io.BytesIO(dpapi(artifact_backup.read_bytes(),decrypt=True))) as archive:
            assert archive.testzip() is None
            assert all(hashlib.sha256(archive.read(name)).hexdigest()==digest for name,digest in entries.items())
        result['artifactBackup']=str(artifact_backup.relative_to(ROOT));result['artifactCount']=len(entries)
        result['artifactArchiveIntegrity']='PASS; decrypt/read verification only, not an off-machine restore'
    (OUT/('backup-'+label+'.json')).write_text(json.dumps(result,indent=2),encoding='utf-8')
    return result


def prepare():
    exists=verify()
    with Connection() as c:
        if not exists:
            if c.sql("SELECT 1 FROM pg_database WHERE datname='"+DB+"'"):raise RuntimeError('Unexpected database owner')
            c.sql('CREATE DATABASE '+DB+" OWNER ai_sqg_owner TEMPLATE template0 ENCODING 'UTF8'")
            c.sql('REVOKE ALL ON DATABASE '+DB+' FROM PUBLIC')
        if PROFILE.exists():
            profiles=json.loads(dpapi(PROFILE.read_bytes(),decrypt=True))
            allowed={**ROLES,'dev-acceptance':'ai_sqg_p1_acceptance','dev-release':'ai_sqg_p1_release'}
            assert set(ROLES)<=set(profiles)<=set(allowed) and all(v['Role']==allowed[k] for k,v in profiles.items())
        else:
            assert not any(c.sql("SELECT 1 FROM pg_roles WHERE rolname='"+role+"'") for role in ROLES.values()), 'Refusing existing unowned role adoption'
            profiles={subject:{'Role':role,'Password':secrets.token_urlsafe(48)} for subject,role in ROLES.items()}
            PROFILE.write_bytes(dpapi(json.dumps(profiles).encode('utf-8')))
        for profile in profiles.values():
            role=profile['Role']
            if c.sql("SELECT 1 FROM pg_roles WHERE rolname='"+role+"'"):
                assert c.sql("SELECT rolcanlogin,rolsuper,rolcreatedb,rolcreaterole,rolreplication,rolbypassrls,rolinherit FROM pg_roles WHERE rolname='"+role+"'")==[['t','f','f','f','f','f','f']]
                continue
            pointer=c.lib.PQencryptPasswordConn(c.handle,profile['Password'].encode(),role.encode(),b'scram-sha-256')
            if not pointer:raise RuntimeError('Cannot prepare local SCRAM role')
            try:
                verifier=C.string_at(pointer).decode('ascii')
                c.sql('CREATE ROLE '+role+" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD '"+verifier+"'",sensitive=True)
            finally:c.lib.PQfreemem(pointer)
    receipt=backup('before-migration')
    assert receipt['restorePass']
    files=['database/schema-draft.sql','database/governance-guards.sql','database/phase1-dev.sql']
    digest=hashlib.sha256(b''.join((ROOT/f).read_bytes() for f in files)).hexdigest()
    marker='AI-SQG Phase1 DEV migration001 '+digest
    patch_digest=hashlib.sha256((ROOT/'database/phase1-dev-002.sql').read_bytes()).hexdigest()
    complete_marker=marker+'|002 '+patch_digest
    with Connection(DB) as c:
        prior=c.sql("SELECT shobj_description(oid,'pg_database') FROM pg_database WHERE datname=current_database()")[0][0]
        if prior not in (marker,complete_marker):
            count=int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])
            if count:raise RuntimeError('Existing schema differs: explicit reviewed migration required; no overwrite')
            c.sql('SET ROLE ai_sqg_owner;REVOKE ALL ON SCHEMA public FROM PUBLIC')
            # One transaction across the three reviewed files, including their deferred checks.
            sql='\n'.join((ROOT/f).read_text('utf-8').replace('BEGIN;','',1).rsplit('COMMIT;',1)[0] for f in files)
            c.sql('BEGIN;'+sql+"COMMENT ON DATABASE "+DB+" IS '"+marker+"';COMMIT;")
        installed=c.sql("SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='design' AND p.proname='phase1_draft_write'")
        if not installed:
            c.sql('SET ROLE ai_sqg_owner')
            c.sql((ROOT/'database/phase1-dev-002.sql').read_text('utf-8'))
        elif prior!=complete_marker:
            receipt_path=OUT/'migration.json'
            assert receipt_path.exists() and json.loads(receipt_path.read_text('utf-8')).get('migration002Sha256')==patch_digest, 'Existing patch cannot be adopted without matching prior receipt'
        c.sql("COMMENT ON DATABASE "+DB+" IS '"+complete_marker+"'")
        assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0])==44
        assert int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0])==40
    (SECRET/'phase1-artifacts').mkdir(exist_ok=True)
    (SECRET/'phase1-cookie-keys').mkdir(exist_ok=True)
    result={'database':DB,'migration':'001+002','sha256':digest,'migration002Sha256':hashlib.sha256((ROOT/'database/phase1-dev-002.sql').read_bytes()).hexdigest(),'tables':44,'rlsTables':40,'beforeMigrationBackup':receipt,
            'credentials':'CurrentUser DPAPI; no admin password available to Host','companyPolicies':'D-01 through D-06 pending',
            'realIdentityE2E':'BLOCKED','realAi':'Not configured; explicit DEV test double only'}
    (OUT/'migration.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
    print('Phase1 DEV migration verified: 44 tables / 40 RLS; protected backup and isolated restore passed. No credential output.')


if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('operation',choices=['prepare','backup']);args=parser.parse_args()
    try:
        prepare() if args.operation=='prepare' else print(json.dumps(backup('after-validation'),indent=2))
    except Exception:
        raise SystemExit('Phase1 DEV preparation failed safely; inspect controlled receipts. No secrets were logged.') from None
