"""Real loopback HTTP + PostgreSQL tests using explicitly synthetic DEV identities only."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import http.cookiejar
import json
import re
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid

ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'scripts'))
from postgres_dev import Connection,SECRET,dpapi,DbError
DB='ai_sqg_phase1_dev';BASE='http://127.0.0.1:5080'
results=[]


class Browser:
    def __init__(self,subject=None):
        self.http=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.csrf=None
        if subject:
            _,page=self.call('/dev',json_result=False)
            token=re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"',page).group(1)
            self.call('/dev/sign-in',urllib.parse.urlencode({'subject':subject,'__RequestVerificationToken':token}).encode(),content_type='application/x-www-form-urlencoded',json_result=False)
            _,context=self.call('/api/context');self.csrf=context['csrf']

    def call(self,path,payload=None,expected=200,content_type='application/json',json_result=True,csrf=True):
        data=payload if isinstance(payload,bytes) else None if payload is None else json.dumps(payload).encode()
        headers={'Content-Type':content_type}
        if csrf and self.csrf:headers['X-CSRF-TOKEN']=self.csrf
        request=urllib.request.Request(BASE+path,data=data,headers=headers)
        try:
            with self.http.open(request,timeout=20) as response:code=response.status;body=response.read()
        except urllib.error.HTTPError as error:code=error.code;body=error.read()
        if code!=expected:
            raise AssertionError('Expected HTTP '+str(expected)+'; received '+str(code)+'; '+body.decode('utf-8',errors='replace')[:260])
        if json_result:
            return code,json.loads(body) if body else None
        return code,body.decode('utf-8',errors='replace')

    def upload(self,p,i,expected,kind='FlowDiagram',previous='',extension='.mmd',data=b'flowchart LR\n A-->B'):
        boundary='ai-sqg-'+uuid.uuid4().hex
        fields={'project':p,'intake':i,'expected':str(expected),'kind':kind,'previous':previous}
        chunks=[]
        for key,value in fields.items():chunks.append(('--'+boundary+'\r\nContent-Disposition: form-data; name="'+key+'"\r\n\r\n'+value+'\r\n').encode())
        chunks.append(('--'+boundary+'\r\nContent-Disposition: form-data; name="file"; filename="synthetic'+extension+'"\r\nContent-Type: application/octet-stream\r\n\r\n').encode()+data+b'\r\n')
        chunks.append(('--'+boundary+'--\r\n').encode())
        return self.call('/actions/attachment',b''.join(chunks),content_type='multipart/form-data; boundary='+boundary,json_result=False)


def check(name,fn):
    try:fn();results.append({'name':name,'status':'PASS'});print('PASS '+name,flush=True)
    except Exception as ex:
        results.append({'name':name,'status':'FAIL','details':str(ex)});print('FAIL '+name+': '+str(ex),flush=True);raise


def raw_rejected(subject,sql,state):
    profiles=json.loads(dpapi((SECRET/'phase1-logins.dpapi').read_bytes(),decrypt=True))
    login=profiles[subject]
    with Connection(DB,login['Role'],password_override=login['Password']) as c:
        c.sql('BEGIN')
        try:
            c.sql(sql);raise AssertionError('Expected database rejection did not occur')
        except DbError as e:assert e.state==state,(e.state,state)
        finally:c.sql('ROLLBACK')


def main():
    anon=Browser();check('Anonymous API access denied',lambda:anon.call('/api/projects',expected=401))
    engineer=Browser('dev-engineer');reviewer=Browser('dev-reviewer');observer=Browser('dev-observer')
    check('CSRF required for state changes',lambda:engineer.call('/api/projects',{'name':'should not exist'},expected=400,csrf=False))
    _,p=engineer.call('/api/projects',{'name':'DEV Phase1 synthetic '+uuid.uuid4().hex[:8]});p=p['id']
    _,source=engineer.call('/api/projects',{'name':'DEV capability source '+uuid.uuid4().hex[:8]});source=source['id']
    private=str(uuid.uuid4())
    with Connection(DB) as c:
        c.sql("INSERT INTO catalog.project VALUES('"+private+"','DEV observer-only fixture')")
        c.sql("INSERT INTO governance.project_membership(project_id,id,subject_id,role) VALUES('"+private+"','"+str(uuid.uuid4())+"','db:ai_sqg_p1_observer','DevObserver')")
    def isolate():
        assert private not in [x['id'] for x in engineer.call('/api/projects')[1]]
        assert p not in [x['id'] for x in observer.call('/api/projects')[1]]
        assert private in [x['id'] for x in observer.call('/api/projects')[1]]
    check('Independent DB identities preserve project read isolation',isolate)
    path='/api/projects/'+p
    check('Unauthorized search does not become no-match',lambda:engineer.call(path+'/search',{'query':'fixture','sources':[private]},expected=403))
    check('Unregistered repository scope is incomplete, not no-match',lambda:assert_equal(observer.call('/api/projects/'+private+'/search',{'query':'fixture','sources':[private]})[1]['conclusion'],'Incomplete'))
    _,created=engineer.call(path+'/intakes',{'text':'Synthetic text-only requirement <script>do_not_execute()</script>'});i=created['id'];case=path+'/intakes/'+i
    read=lambda:engineer.call(case)[1]
    def text_only():
        current=read();assert current['state']=='Draft' and current['draft']['artifacts'][0]['kind']=='Requirement' and not current['draft']['versions']
    check('Text-only intake creates persistent design draft without Repository',text_only)
    check('Intake access in another project denied',lambda:observer.call(case,expected=403))
    check('No modules means no submission',lambda:engineer.call(case+'/submit',{'expected':read()['rowVersion'],'proposalIds':[]},expected=400))
    def advice():
        _,response=engineer.call(case+'/analyze',{'expected':read()['rowVersion']});assert response['isTestDouble']
        current=read();assert current['state']=='Draft' and len(current['draft']['proposals'])==3 and not current['draft']['versions']
        assert any(a['authorSubject']=='DEV-TEST-DOUBLE' for a in current['draft']['artifacts'])
        artifact=next(a for a in current['draft']['artifacts'] if a['authorSubject']=='DEV-TEST-DOUBLE')
        advice=json.loads(engineer.call(case+'/artifacts/'+artifact['artifactId'],json_result=False)[1])
        assert advice['IsTestDouble'] is True and advice['ToolVersion']=='1.0' and advice['SourceIdentifier']=='DEV-TEST-DOUBLE'
    check('Explicit AI test double proposes modules and never approves',advice)
    check('Cannot propose a formally shared module directly',lambda:engineer.call(case+'/proposals',{'expected':read()['rowVersion'],'responsibility':'fixture','contract':'fixture','reason':'fixture','reuse':'fixture','noSplit':'fixture','classification':'Shared'},expected=400))
    check('Attachment upload uses real multipart UI route',lambda:engineer.upload(p,i,read()['rowVersion']))
    first=next(a for a in read()['draft']['artifacts'] if a['kind']=='FlowDiagram')
    check('Attachment update retains a predecessor',lambda:engineer.upload(p,i,read()['rowVersion'],previous=first['artifactId'],data=b'flowchart LR\n A-->C'))
    second=next(a for a in read()['draft']['artifacts'] if a['kind']=='FlowDiagram');assert second['previousArtifactId']==first['artifactId'] and second['version']==2
    check('Historical attachment remains downloadable',lambda:assert_equal(engineer.call(case+'/artifacts/'+first['artifactId'],json_result=False)[1],'flowchart LR\n A-->B'))
    check('Unauthorized attachment download denied',lambda:observer.call(case+'/artifacts/'+second['artifactId'],expected=403))
    def executable_upload():
        try:engineer.upload(p,i,read()['rowVersion'],extension='.exe')
        except AssertionError as ex:
            assert 'received 400' in str(ex);return
        raise AssertionError('Executable attachment was accepted')
    check('Executable attachment is rejected',executable_upload)
    _,html=engineer.call('/design/'+p+'/'+i,json_result=False)
    check('Blazor encodes requirements and renders real form controls',lambda:assert_true('<script>do_not_execute()' not in html and '&lt;script&gt;' in html and '/actions/submit' in html and 'DEV-TEST-DOUBLE' in html))
    def submit():
        from guided_fixture import prepare_fixture
        chosen=[x['proposalId'] for x in read()['draft']['proposals']]
        prepare_fixture(engineer,p,i,chosen)
        current=read();_,x=engineer.call(case+'/submit',{'expected':current['rowVersion'],'proposalIds':chosen});return x['version']
    version1=submit()
    check('Engineer cannot approve even with spoofed request identity',lambda:engineer.call(case+'/decide',{'expected':read()['rowVersion'],'version':version1,'decision':'Approved','reason':'fixture','humanSubjectId':'dev-reviewer'},expected=403))
    check('Wrong submitted design version denied',lambda:reviewer.call(case+'/decide',{'expected':read()['rowVersion'],'version':str(uuid.uuid4()),'decision':'Approved','reason':'fixture'},expected=409))
    def return_design():
        reviewer.call(case+'/decide',{'expected':read()['rowVersion'],'version':version1,'decision':'ChangesRequested','reason':'DEV synthetic: clarify adapter responsibility'})
        current=read();assert current['state']=='ChangesRequested' and len(current['decisions'])==1 and current['draft']['versions'][0]['baseline'] is None
    check('Human return preserves decision and unapproved version',return_design)
    engineer.call(case+'/proposals',{'expected':read()['rowVersion'],'responsibility':'Revised fixture adapter boundary','contract':'IAdapterV2','reason':'Respond to reviewer','reuse':'Candidate only','noSplit':'Keep one cohesive adapter','classification':'SharedCandidate'})
    version2=submit();assert version2!=version1
    check('Old version cannot reuse approval after resubmission',lambda:reviewer.call(case+'/decide',{'expected':read()['rowVersion'],'version':version1,'decision':'Approved','reason':'fixture'},expected=409))
    def approve():
        reviewer.call(case+'/decide',{'expected':read()['rowVersion'],'version':version2,'decision':'Approved','reason':'DEV synthetic independent review only'})
        current=read();assert current['state']=='Approved' and len(current['draft']['versions'])==2 and len(current['decisions'])==2
        assert current['draft']['versions'][0]['baseline'] and current['draft']['versions'][1]['baseline'] is None
    check('Independent reviewer freezes exact resubmitted baseline',approve)
    check('Approved draft cannot be changed',lambda:engineer.call(case+'/analyze',{'expected':read()['rowVersion']},expected=409))
    check('Duplicate human approval rejected',lambda:reviewer.call(case+'/decide',{'expected':read()['rowVersion'],'version':version2,'decision':'Approved','reason':'fixture'},expected=409))
    check('Real audit history includes return resubmit and approval',lambda:assert_true({'Gate1Returned','Gate1Approved','Gate1Submitted'}.issubset({x[0] for x in read()['events']})))
    engineer.call('/api/projects/'+source+'/capabilities',{'name':'Fixture capability','version':'1.0','responsibility':'Controlled synthetic capability','contract':'IFixture.Read'})
    check('Authorized cross-project capability lookup',lambda:assert_true(len(engineer.call(path+'/search',{'query':'Fixture capability','sources':[source]})[1]['matches'])==1))
    check('Explicit scoped zero-match search persists',lambda:assert_equal(engineer.call(path+'/search',{'query':uuid.uuid4().hex,'sources':[source]})[1]['conclusion'],'NoMatches'))
    check('Engineer has no raw approval write privilege',lambda:raw_rejected('dev-engineer','INSERT INTO governance.approval DEFAULT VALUES','42501'))
    check('Reviewer has no final release write privilege',lambda:raw_rejected('dev-reviewer','INSERT INTO governance.final_release_decision DEFAULT VALUES','42501'))
    check('Application identity cannot overwrite historical decisions',lambda:raw_rejected('dev-reviewer','UPDATE governance.approval SET reason=reason','42501'))
    check('Submitted design snapshot membership is sealed',lambda:raw_rejected('dev-engineer',"INSERT INTO design.version_artifact(project_id,id,design_version_id,artifact_id) SELECT project_id,gen_random_uuid(),design_version_id,artifact_id FROM design.version_artifact WHERE project_id='"+p+"' LIMIT 1",'P0001'))
    # Even forged, otherwise-readable metadata cannot cross the artifact project's boundary.
    _,locator=engineer.call(path+'/intakes',{'text':'DEV forged locator negative fixture'});locator=locator['id'];fake=str(uuid.uuid4())
    profiles=json.loads(dpapi((SECRET/'phase1-logins.dpapi').read_bytes(),decrypt=True));login=profiles['dev-engineer']
    with Connection(DB,login['Role'],password_override=login['Password']) as c:
        c.sql("INSERT INTO design.design_artifact(project_id,id,intake_id,version,kind,origin,author_subject,content_digest,store_id,object_key,confirmation) VALUES('"+p+"','"+fake+"','"+locator+"',1,'Other','Human','dev-engineer','"+'0'*64+"','phase1-dev','"+private+"/forged.txt','Draft')")
    check('Forged cross-project artifact locator is denied before file access',lambda:engineer.call(path+'/intakes/'+locator+'/artifacts/'+fake,expected=403))
    # Two real HTTP transactions compete for the same case version; only one may freeze.
    _,other=engineer.call(path+'/intakes',{'text':'Synthetic parallel Gate1 case'});j=other['id'];parallel=path+'/intakes/'+j
    current=engineer.call(parallel)[1]
    engineer.call(parallel+'/proposals',{'expected':current['rowVersion'],'responsibility':'Internal fixture','contract':'IRun','reason':'Initial program','reuse':'Internal','noSplit':'One cohesive operation','classification':'Internal'})
    from guided_fixture import prepare_fixture
    prepare_fixture(engineer,p,j)
    current=engineer.call(parallel)[1]
    _,sent=engineer.call(parallel+'/submit',{'expected':current['rowVersion'],'proposalIds':engineer.call('/api/work/'+p+'/'+j+'/preparation')[1]['proposalIds']})
    current=reviewer.call(parallel)[1]
    payload={'expected':current['rowVersion'],'version':sent['version'],'decision':'Approved','reason':'Parallel DEV fixture'}
    def compete():
        try:reviewer.call(parallel+'/decide',payload);return 200
        except AssertionError as ex:
            if 'received 409' in str(ex):return 409
            raise
    def concurrency():
        with ThreadPoolExecutor(max_workers=2) as pool:codes=list(pool.map(lambda _:compete(),range(2)))
        assert sorted(codes)==[200,409]
    check('Concurrent human decisions freeze once and reject stale version',concurrency)
    report={'database':DB,'project':p,'intake':i,'approvedVersion':version2,'parallelIntake':j,
        'results':results,'pass':len(results),'fail':0,'realOidc':'BLOCKED','realAi':'Not configured; deterministic test double only',
        'm0E2EBlocked':4,'companyDecisions':'D-01 through D-06 pending'}
    (ROOT/'artifacts/verification/phase1/http-results.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    print('Phase1 DEV HTTP integration: '+str(len(results))+' PASS; real OIDC and four governance E2E remain BLOCKED.')


def assert_true(value):assert value
def assert_equal(actual,expected):assert actual==expected

if __name__=='__main__':
    try:main()
    except Exception:
        (ROOT/'artifacts/verification/phase1/http-failed.json').write_text(json.dumps({'results':results},indent=2),encoding='utf-8')
        raise
