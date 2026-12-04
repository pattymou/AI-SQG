"""Restart only the PID-verified local DEV Host; verify durable data and cookie keys."""
from pathlib import Path
import json
import subprocess
import sys
from verify_http import Browser

ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'scripts'))
from postgres_dev import Connection

report=json.loads((ROOT/'artifacts/verification/phase1/http-results.json').read_text('utf-8'))
path='/api/projects/'+report['project']+'/intakes/'+report['intake']
browser=Browser('dev-reviewer');before=browser.call(path)[1]
artifact=next(x for x in before['draft']['artifacts'] if x['kind']=='FlowDiagram')['artifactId']
content=browser.call(path+'/artifacts/'+artifact,json_result=False)[1]
for arguments in (['-Stop'],['-Background']):
    # The background Host must not inherit a PIPE that communicate() waits to close.
    result=subprocess.run(['powershell.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',str(ROOT/'scripts/start-dev.ps1'),*arguments],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,timeout=40)
    if result.returncode:raise RuntimeError('Controlled DEV Host restart failed; no credentials logged')
after=browser.call(path)[1]  # Existing signed cookie survives restart; no synthetic re-login.
assert before['state']==after['state']=='Approved'
assert before['draft']['versions']==after['draft']['versions']
assert before['decisions']==after['decisions']
assert before['events']==after['events']
assert browser.call(path+'/artifacts/'+artifact,json_result=False)[1]==content
checks=[{'name':name,'status':'PASS'} for name in (
    'Existing signed DEV cookie works after Host restart',
    'Approved baseline versions and decision history survive Host restart',
    'Protected attachment bytes survive Host restart',
    'Audit events survive Host restart')]
with Connection('ai_sqg_phase1_dev') as c:
    inventory={'tables':int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance')")[0][0]),
        'rlsTables':int(c.sql("SELECT count(*) FROM pg_tables WHERE schemaname IN ('catalog','design','reviews','governance') AND rowsecurity")[0][0]),
        'foreignKeys':int(c.sql("SELECT count(*) FROM pg_constraint k JOIN pg_class t ON t.oid=k.conrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE n.nspname IN ('catalog','design','reviews','governance') AND k.contype='f'")[0][0]),
        'triggers':int(c.sql("SELECT count(*) FROM pg_trigger g JOIN pg_class t ON t.oid=g.tgrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE n.nspname IN ('catalog','design','reviews','governance') AND NOT g.tgisinternal")[0][0])}
    additions=int(c.sql("SELECT count(*) FROM pg_trigger g JOIN pg_class t ON t.oid=g.tgrelid JOIN pg_namespace n ON n.oid=t.relnamespace WHERE NOT g.tgisinternal AND ((n.nspname='governance' AND t.relname='final_release_decision' AND g.tgname='workbench_close') OR (n.nspname='design' AND t.relname='requirement' AND g.tgname='phase1_draft'))")[0][0])
    assert additions in (0,2)
    engineering_guard=int(c.sql("SELECT count(*) FROM pg_trigger WHERE tgrelid='design.design_baseline'::regclass AND tgname='engineer_identity' AND NOT tgisinternal")[0][0])
    assert engineering_guard==1
    assert inventory=={'tables':44,'rlsTables':40,'foreignKeys':115,'triggers':67+additions+engineering_guard}
    assert c.sql("SELECT has_database_privilege('ai_sqg_app','ai_sqg_phase1_dev','CONNECT')")==[['f']]
    assert c.sql("SELECT bool_and(NOT rolsuper AND NOT rolcreatedb AND NOT rolcreaterole AND NOT rolreplication AND NOT rolbypassrls AND NOT rolinherit) FROM pg_roles WHERE rolname LIKE 'ai_sqg_p1_%'")==[['t']]
checks.append({'name':f"44 tables, 115 FK, {inventory['triggers']} triggers, 40 RLS and least privilege retained",'status':'PASS'})
result={'results':checks,'pass':len(checks),'fail':0,'inventory':inventory,'realIdentityE2E':'BLOCKED'}
(ROOT/'artifacts/verification/phase1/persistence-results.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
for item in checks:print('PASS '+item['name'])
