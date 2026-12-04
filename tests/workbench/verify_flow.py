"""Actual DEV HTTP operation tests; no uploaded program is ever executed."""
from pathlib import Path
import io
import json
import sys
import uuid
import zipfile
ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'tests/phase1'));sys.path.insert(0,str(ROOT/'scripts'))
from verify_http import Browser
from guided_fixture import prepare_fixture
from postgres_dev import Connection

OUT=ROOT/'artifacts/verification/workbench';OUT.mkdir(parents=True,exist_ok=True)
results=[]


def check(name,fn):
    try:fn();results.append({'name':name,'status':'PASS'});print('PASS '+name,flush=True)
    except Exception as ex:results.append({'name':name,'status':'FAIL','details':str(ex)});raise


def yes(value):assert value
def human_reason(value):
    try:return json.loads(value).get('reason',value)
    except (json.JSONDecodeError,AttributeError):return value


def archive(files):
    memory=io.BytesIO()
    with zipfile.ZipFile(memory,'w',zipfile.ZIP_DEFLATED) as z:
        for name,text in files.items():z.writestr(name,text)
    return memory.getvalue()


def code(browser,path,baseline,package,expected=200,repository='',commit=''):
    boundary='sqg-'+uuid.uuid4().hex;data=[]
    fields={'baseline':baseline,'repository':repository,'commit':commit,'instructions':'Synthetic DEV source: read documentation; platform must not execute this package.',
            'tests':'Synthetic engineer supplied test note; no platform execution or real DUT verification claimed.'}
    for key,value in fields.items():data.append(('--'+boundary+'\r\nContent-Disposition: form-data; name="'+key+'"\r\n\r\n'+str(value)+'\r\n').encode())
    if package is not None:data.append(('--'+boundary+'\r\nContent-Disposition: form-data; name="code"; filename="source.zip"\r\nContent-Type: application/zip\r\n\r\n').encode()+package+b'\r\n')
    data.append(('--'+boundary+'--\r\n').encode())
    return browser.call(path+'/code',b''.join(data),expected=expected,content_type='multipart/form-data; boundary='+boundary)


def main():
    engineer=Browser('dev-engineer');reviewer=Browser('dev-reviewer');rd=Browser('dev-acceptance');release=Browser('dev-release');observer=Browser('dev-observer')
    text='讀取CSV量測檔，檢查欄位及空值，彙整為每日報表。讓RD不用重複貼上資料，資料錯誤時顯示可修正的原因。'
    _,created=engineer.call('/api/work',{'text':text,'name':'量測資料自動彙整｜完整流程驗收'});p=created['project'];i=created['intake']
    path='/api/work/'+p+'/'+i;legacy='/api/projects/'+p+'/intakes/'+i
    read=lambda:engineer.call(path)[1]
    def home():
        html=engineer.call('/',json_result=False)[1]
        assert all(label in html for label in ('我要開發新程式','我的開發案件','等待我處理的事項','已完成的審核報告'))
        assert '尚未啟用真實 AI 分析' in html and '>Gate 1<' not in html
    check('Engineer home is task-oriented with four actual entry points',home)
    check('Project and first text-only requirement created in one operation',lambda:yes(read()['design']['state']=='Draft' and read()['name'].startswith('量測')))
    check('Unauthorized project work view denied',lambda:observer.call(path,expected=403))
    check('Premature closure without approved design denied',lambda:release.call(path+'/close',{'run':str(uuid.uuid4()),'reason':'Synthetic premature attempt'},expected=409))
    def analyze():engineer.call(legacy+'/analyze',{'expected':read()['design']['rowVersion']})
    analyze()
    def guidance():
        g=read()['guidance'];assert len(g['sections'])==7 and g['aiStatus']=='尚未啟用真實 AI 分析'
        assert any('CSV' in item['evidence'] for item in g['sections']) and g['proposalIds']
    check('Text-only preflight covers seven evidence-linked topics without claiming AI',guidance)
    engineer.upload(p,i,read()['design']['rowVersion'],kind='FlowDiagram',data=b'flowchart LR\n Import-->Validate-->Report')
    check('Changed attachment makes old design preparation stale',lambda:engineer.call(path+'/submit-design',{'expected':read()['design']['rowVersion']},expected=400))
    changed=text+' API欄位版本變更時須隔離，成功時顯示已處理筆數。'
    engineer.call(path+'/revise',{'expected':read()['design']['rowVersion'],'text':changed})
    analyze();check('Requirement revision is persistent and can be reanalyzed',lambda:yes(read()['design']['draft']['text']==changed and read()['guidanceCurrent']))
    prepare_fixture(engineer,p,i)
    _,sent=engineer.call(path+'/submit-design',{'expected':read()['design']['rowVersion']});v1=sent['version']
    check('AI and engineering submission do not approve design',lambda:yes(read()['design']['state']=='AwaitingHuman' and read()['baseline'] is None))
    check('Engineer cannot approve own design',lambda:engineer.call(legacy+'/decide',{'expected':read()['design']['rowVersion'],'version':v1,'decision':'Approved','reason':'Synthetic wrong actor'},expected=403))
    reviewer.call(legacy+'/decide',{'expected':read()['design']['rowVersion'],'version':v1,'decision':'ChangesRequested','reason':'請補充資料格式變更與復原方式。'})
    check('Human design return produces actionable task',lambda:yes(read()['progress']=='需求待補充'))
    engineer.call(path+'/revise',{'expected':read()['design']['rowVersion'],'text':changed+' 格式不符不寫入結果，保留原檔並可重新選擇。'})
    analyze();prepare_fixture(engineer,p,i);_,sent=engineer.call(path+'/submit-design',{'expected':read()['design']['rowVersion']});v2=sent['version']
    check('Design resubmission creates a new version',lambda:yes(v2!=v1))
    reviewer.call(legacy+'/decide',{'expected':read()['design']['rowVersion'],'version':v2,'decision':'Approved','reason':'DEV人工確認輸入／輸出、資料格式、復原與工作分工。'})
    baseline=read()['baseline']
    check('Approved design moves engineering task to complete-code submission',lambda:yes(read()['progress']=='開發中' and '完成開發後提交程式碼' in read()['next']))
    check('Approved development document can be obtained',lambda:yes('保留原檔' in engineer.call(path+'/design-file',json_result=False)[1]))
    check('Wrong design baseline cannot receive code',lambda:code(engineer,path,str(uuid.uuid4()),archive({'program.py':'print(1)'}),expected=409))
    _,git=code(engineer,path,baseline,None,repository='https://example.invalid/authorized-repo.git',commit='a'*40)
    check('Git reference is saved but unavailable source is not pretended reviewed',lambda:yes(read()['report']['inspection']['category']=='InsufficientInformation' and read()['report']['inspection']['files']==[]))
    check('Git source lacking contents cannot obtain quality approval',lambda:reviewer.call(path+'/quality',{'run':git['run'],'expected':read()['codeCounter'],'approve':True,'checkedDesign':True,'reason':'Synthetic blocked attempt','majorChange':False},expected=409))
    code(engineer,path,baseline,archive({'README.md':'Documentation only; no program source is available.'}))
    check('Documentation-only ZIP cannot be treated as reviewed program source',lambda:yes(read()['report']['inspection']['category']=='InsufficientInformation'))
    malicious=archive({'../escape.py':'print("not executed")'})
    check('Unsafe ZIP path rejected without extraction',lambda:code(engineer,path,baseline,malicious,expected=400))
    check('Unregistered identities cannot submit source into another project',lambda:code(observer,path,baseline,archive({'x.py':'x=1'}),expected=403))
    secret='SYNTHETIC_ONLY_DO_NOT_USE'
    _,bad=code(engineer,path,baseline,archive({'settings.py':'password = "'+secret+'"\n'}))
    def evidence():
        r=read()['report'];assert r['inspection']['category']=='MustFix' and len(r['inspection']['issues'])>=1
        issue=r['inspection']['issues'][0];assert issue['file']=='settings.py' and issue['line']==1 and issue['severity']=='High' and issue['improvement']
        assert secret not in json.dumps(r)
        html=reviewer.call('/work/'+p+'/'+i,json_result=False)[1]
        assert 'Synthetic DEV source' in html and 'Synthetic engineer supplied test note' in html and 'v@a.Version' not in html
    check('Static issue has redacted evidence, severity, certainty and improvement',evidence)
    marker=ROOT/'artifacts/verification/workbench'/('untrusted-executed-'+uuid.uuid4().hex)
    source='from pathlib import Path\nPath('+repr(str(marker))+').write_text("unexpected")\ndef normalize(value):\n    return value.strip()\n'
    package=archive({'core/normalize.py':source,'README.md':'Synthetic DEV source package; do not run.'})
    _,clean=code(engineer,path,baseline,package)
    check('Corrections create a new immutable source review version',lambda:yes(clean['run']!=bad['run'] and read()['report']['inspection']['category']=='PassRecommendation'))
    check('Uploaded Python is never executed by inspection',lambda:yes(not marker.exists()))
    def quality(approve,reason,major=False):
        r=read();return reviewer.call(path+'/quality',{'run':r['report']['run'],'expected':r['codeCounter'],'approve':approve,'checkedDesign':approve,'reason':reason,'majorChange':major})
    quality(False,'DEV人工退回：請補充空值與格式錯誤的測試說明。')
    check('Human quality return is visible and enables resubmission',lambda:yes(read()['progress']=='程式需要修正' and any('請補充空值' in human_reason(d[2]) for d in read()['decisions'])))
    old=clean['run'];_,clean=code(engineer,path,baseline,package)
    check('Prior review run cannot approve resubmitted code',lambda:reviewer.call(path+'/quality',{'run':old,'expected':read()['codeCounter'],'approve':True,'checkedDesign':True,'reason':'Synthetic stale approval','majorChange':False},expected=409))
    quality(True,'DEV人工補充核對設計、模組分工、資安與測試紀錄；無阻擋項。此為合成資料流程測試。')
    check('Human quality confirmation advances to independent RD acceptance',lambda:yes(read()['qualityApproval'] and read()['progress']=='等待使用驗收'))
    check('Engineer cannot close a quality-approved case',lambda:engineer.call(path+'/close',{'run':clean['run'],'reason':'Synthetic wrong actor'},expected=403))
    check('Missing RD acceptance prevents authorized closure',lambda:release.call(path+'/close',{'run':clean['run'],'reason':'Synthetic premature closure'},expected=400))
    check('Engineer cannot stand in for independent RD',lambda:engineer.call(path+'/accept',{'run':clean['run'],'accepted':True,'scenario':'Synthetic','observations':'Synthetic','manual':1,'repeats':0,'switches':0},expected=403))
    rd.call(path+'/accept',{'run':clean['run'],'accepted':False,'scenario':'DEV合成驗收情境：錯誤格式操作','observations':'合成紀錄：錯誤提示需改善；此測試不代表平台執行了提交程式。','manual':4,'repeats':1,'switches':2})
    check('RD return invalidates forward progress and requests engineering correction',lambda:yes(read()['progress']=='程式需要修正' and read()['acceptanceApproval'] is None))
    _,clean=code(engineer,path,baseline,package);quality(True,'DEV人工確認本次修訂及證據，無未解阻擋；合成流程測試。')
    rd.call(path+'/accept',{'run':clean['run'],'accepted':True,'scenario':'DEV合成操作驗收：匯入、欄位檢查、結果與復原','observations':'合成測試紀錄：由獨立DEV角色記錄結果，不是實際DUT執行證明。','manual':3,'repeats':0,'switches':1})
    check('RD acceptance is fixed to current quality source version',lambda:yes(read()['acceptanceApproval'] and read()['progress']=='等待授權結案'))
    check('Quality reviewer cannot perform independent final closure',lambda:reviewer.call(path+'/close',{'run':clean['run'],'reason':'Synthetic separation attempt'},expected=403))
    _,closed=release.call(path+'/close',{'run':clean['run'],'reason':'DEV授權角色核對三階段同來源證據及無阻擋項；非公司政策或Production核准。'})
    check('Independent authorized DEV closure persists full approval chain',lambda:yes(read()['closure']==closed['id'] and read()['progress']=='已結案（DEV）'))
    check('Closed version cannot be silently overwritten with another code submission',lambda:code(engineer,path,baseline,package,expected=400))
    check('Historical must-fix report remains retrievable after correction and closure',lambda:yes(engineer.call(path+'/reports/'+bad['run'])[1]['inspection']['category']=='MustFix'))
    check('No uploaded program executed during complete workflow',lambda:yes(not marker.exists()))

    def ready_case(name):
        _,c=engineer.call('/api/work',{'name':name,'text':text});cp=c['project'];ci=c['intake'];wp='/api/work/'+cp+'/'+ci;lp='/api/projects/'+cp+'/intakes/'+ci
        v=engineer.call(wp)[1];engineer.call(lp+'/analyze',{'expected':v['design']['rowVersion']});v=engineer.call(wp)[1]
        prepare_fixture(engineer,cp,ci);v=engineer.call(wp)[1]
        _,sent=engineer.call(wp+'/submit-design',{'expected':v['design']['rowVersion']});v=engineer.call(wp)[1]
        reviewer.call(lp+'/decide',{'expected':v['design']['rowVersion'],'version':sent['version'],'decision':'Approved','reason':'DEV截圖／反向驗證用設計確認，非公司批准。'})
        return c,wp,lp
    screenshot_bad,bp,_=ready_case('CSV匯入安全修正｜待處理範例');bv=engineer.call(bp)[1]
    code(engineer,bp,bv['baseline'],archive({'config.py':'password = "SYNTHETIC_TEST_VALUE"\n'}))
    screenshot_ready,rp,_=ready_case('每日量測報表｜待提交程式範例')
    # Major design change really reopens design and creates the existing ChangeRequest model.
    major,mp,ml=ready_case('外部介面變更｜設計重審驗證');mv=engineer.call(mp)[1];old_base=mv['baseline'];_,ms=code(engineer,mp,old_base,package);mv=engineer.call(mp)[1]
    reviewer.call(mp+'/quality',{'run':ms['run'],'expected':mv['codeCounter'],'approve':False,'checkedDesign':False,'reason':'DEV人工確認外部API介面重大偏離核准設計，需重新確認。','majorChange':True})
    check('Major implementation deviation returns to design review without deleting baseline',lambda:yes(engineer.call(mp)[1]['design']['state']=='ChangesRequested' and engineer.call(mp)[1]['baseline']==old_base))
    mv=engineer.call(mp)[1];engineer.call(mp+'/revise',{'expected':mv['design']['rowVersion'],'text':text+' 新增外部API，將其版本與逾時風險分離。'});mv=engineer.call(mp)[1]
    engineer.call(ml+'/analyze',{'expected':mv['design']['rowVersion']});prepare_fixture(engineer,major['project'],major['intake']);mv=engineer.call(mp)[1];_,sent=engineer.call(mp+'/submit-design',{'expected':mv['design']['rowVersion']});mv=engineer.call(mp)[1]
    reviewer.call(ml+'/decide',{'expected':mv['design']['rowVersion'],'version':sent['version'],'decision':'Approved','reason':'DEV人工確認變更後設計。'})
    check('Previous baseline cannot be reused after changed design approval',lambda:code(engineer,mp,old_base,package,expected=409))
    with Connection('ai_sqg_phase1_dev') as db:
        count=db.sql("SELECT count(*) FROM design.design_change_request WHERE project_id='"+major['project']+"'")[0][0]
        assert int(count)>=1
        assert db.sql("SELECT count(*) FROM governance.release_gate WHERE project_id='"+p+"' AND decision_id='"+closed['id']+"'")[0][0]=='3'
    check('Design change request and three-gate closure links exist durably',lambda:yes(True))
    payload={'results':results,'pass':len(results),'fail':0,'realAi':'NOT ENABLED','realOidc':'BLOCKED','companyDecisions':'D-01 through D-06 pending',
      'main':{'project':p,'intake':i,'closure':closed['id'],'run':clean['run']},'screenshots':{'main':{'project':p,'intake':i},'mustFix':screenshot_bad,'development':screenshot_ready,'designChange':major}}
    (OUT/'flow-results.json').write_text(json.dumps(payload,ensure_ascii=False,indent=2),encoding='utf-8')
    print('Workbench flow:',len(results),'PASS; real AI/OIDC and formal policy remain unavailable. No submitted source executed.')


if __name__=='__main__':
    try:main()
    except Exception:
        (OUT/'flow-failed.json').write_text(json.dumps({'results':results},ensure_ascii=False,indent=2),encoding='utf-8');raise
