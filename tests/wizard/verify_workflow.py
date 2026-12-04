"""New engineering basis + legacy formal safeguards; synthetic DEV data only."""
import sys,json,io,zipfile,uuid
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'tests/phase1'));sys.path.insert(0,str(ROOT/'tests/workbench'))
from verify_http import Browser,raw_rejected
from guided_fixture import prepare_fixture
from verify_flow import code,archive
from postgres_dev import Connection
OUT=ROOT/'artifacts/verification/wizard';OUT.mkdir(parents=True,exist_ok=True)
def main():
    e=Browser('dev-engineer');r=Browser('dev-reviewer');rd=Browser('dev-acceptance');release=Browser('dev-release');o=Browser('dev-observer');checks=[]
    def check(name,value):assert value,name;checks.append({'name':name,'status':'PASS'});print('PASS '+name,flush=True)
    c=e.call('/api/work',{'text':'做一個KM系統，部門人員需要搜尋與問答；來源與驗收方式尚未決定。','name':'Wizard工程師確認與最終治理（合成）'})[1];p=c['project'];i=c['intake'];w=f'/api/work/{p}/{i}';l=f'/api/projects/{p}/intakes/{i}'
    state=lambda:e.call(w+'/preparation')[1];case=lambda:e.call(l)[1]
    def act(action,**kw):return e.call(w+'/preparation',{'expected':case()['rowVersion'],'edit':{'action':action,**kw}})[1]
    def page(step):
        html=e.call(f'/work/{p}/{i}',json_result=False)[1]
        assert html.count('data-wizard-step=')==1 and f'data-wizard-step="{step}"' in html and f'data-current-step="{step}"' in html
    page(1);check('Exactly one step and matching progress on creation',state()['step']==1)
    e.upload(p,i,case()['rowVersion'],kind='FlowDiagram',extension='.png',data=b'\x89PNG\r\n\x1a\nsynthetic-unread-visual')
    act('navigate',step=2);page(2);check('Saved navigation restores from a new authenticated session',Browser('dev-engineer').call(w+'/preparation')[1]['step']==2)
    act('read');check('Image is not falsely analyzed without visual AI',any(d['status']=='NeedsHuman' and not d['text'] for d in state()['documents']))
    act('answers',answers={'users':'部門人員','features':'搜尋、問答、分析都要','acceptance':'不曉得','data':'不知道','security':'尚未決定','integration':'請提供建議'})
    s=act('draft');page(3);check('Unknown facts allow a clearly local draft',s['step']==3 and s['pendingItems'] and '本機規則整理' in s['designText'])
    s=act('save',step=4,designText=s['designText'],proposalIds=s['proposalIds']);page(4);check('Fourth page and progress both persist as 4',state()['step']==4)
    r.call(w+'/engineer-confirm',{'expected':case()['rowVersion'],'confirmed':True},expected=403)
    e.call(w+'/engineer-confirm',{'expected':case()['rowVersion'],'confirmed':False},expected=400)
    prior=case()['rowVersion'];b=e.call(w+'/engineer-confirm',{'expected':prior,'confirmed':True})[1]['baseline']
    check('Engineer can confirm with no pre-development reviewer',case()['state']=='EngineerConfirmed')
    e.call(w+'/engineer-confirm',{'expected':prior,'confirmed':True},expected=409)
    with Connection('ai_sqg_phase1_dev') as db:
        assert db.sql("SELECT count(*) FROM governance.approval WHERE project_id='"+p+"'")==[['0']]
        assert db.sql("SELECT baseline_kind,approval_id IS NULL,confirmed_by FROM design.design_baseline WHERE project_id='"+p+"' AND id='"+b+"'")==[['EngineerConfirmedDEV','t','dev-engineer']]
    check('Engineering basis is not fabricated as an approved Gate1 receipt',True)
    spec=e.call(w+'/design-file',json_result=False)[1];check('Fourth-step specification downloads with provenance and non-quality label','ENGINEER-CONFIRMED DEV DESIGN' in spec and '不曉得' in spec)
    e.call(w+'/begin-development',{'expected':case()['rowVersion']})
    html=e.call(f'/work/{p}/{i}',json_result=False)[1]
    check('Start development leaves the Wizard and exposes code submission',case()['state']=='Developing' and 'data-wizard-step=' not in html and '/work-actions/code' in html)
    o.call(w,expected=403);check('Other project identities remain isolated',True)
    e.call(w+'/close',{'run':str(uuid.uuid4()),'reason':'Synthetic unauthorized closure'},expected=403)
    code(e,w,str(uuid.uuid4()),archive({'app.py':'def run():\n    return 1\n'}),expected=409)
    check('Wrong design version and engineer final release are rejected',True)
    bad=code(e,w,b,archive({'settings.py':'password = "SYNTHETIC_ONLY"\n'}))[1]
    check('Blocking source issues still require correction in engineering mode',e.call(w)[1]['report']['inspection']['category']=='MustFix')
    submitted=code(e,w,b,archive({'app.py':'def run():\n    return 1\n'}))[1];view=e.call(w)[1]
    check('Code review is bound to exact engineering baseline and source',view['report']['baseline']==b and view['report']['run']==submitted['run'])
    r.call(w+'/quality',{'run':submitted['run'],'expected':view['codeCounter'],'approve':False,'checkedDesign':False,'reason':'Synthetic quality return; add test evidence','majorChange':False})
    check('Human code return allows correction without discarding engineering design',e.call(w)[1]['progress']=='程式需要修正' and case()['state']=='Developing')
    previous=submitted['run'];submitted=code(e,w,b,archive({'app.py':'def run():\n    return 2\n'}))[1];view=e.call(w)[1]
    r.call(w+'/quality',{'run':previous,'expected':view['codeCounter'],'approve':True,'checkedDesign':True,'reason':'Stale source must reject','majorChange':False},expected=409)
    check('Resubmission rejects approval of prior source run',submitted['run']!=previous)
    e.call(w+'/quality',{'run':submitted['run'],'expected':view['codeCounter'],'approve':True,'checkedDesign':True,'reason':'Wrong actor','majorChange':False},expected=403)
    r.call(w+'/quality',{'run':submitted['run'],'expected':view['codeCounter'],'approve':True,'checkedDesign':True,'reason':'DEV合成人工品質替代驗證：已核對設計、來源、安全及維護性；非真實AI達標。','majorChange':False})
    release.call(w+'/close',{'run':submitted['run'],'reason':'Missing RD must block'},expected=400)
    check('Post-code quality remains human-authorized and missing RD blocks final release',True)
    rd.call(w+'/accept',{'run':submitted['run'],'accepted':True,'scenario':'DEV合成操作驗收','observations':'測試來源只作靜態資料；合成紀錄不代表平台執行未知程式。','manual':1,'repeats':0,'switches':1})
    e.call(w+'/final-return',{'run':submitted['run'],'reason':'Wrong final actor'},expected=403)
    release.call(w+'/final-return',{'run':submitted['run'],'reason':'Synthetic final human return; improve test documentation'})
    check('Independent final human may return without producing a release',e.call(w)[1]['progress']=='程式需要修正' and e.call(w)[1]['closure'] is None)
    release.call(w+'/close',{'run':submitted['run'],'reason':'Returned source cannot be released'},expected=409)
    check('Returned final decision cannot be bypassed by reusing old approvals',True)
    raw_rejected('dev-release',"INSERT INTO governance.final_release_decision(project_id,id,design_version_id,baseline_id,design_digest,revision_id,approval_id,decided_at,snapshot_digest) SELECT project_id,target_id,design_version_id,baseline_id,design_digest,revision_id,id,clock_timestamp(),snapshot_digest FROM governance.approval WHERE project_id='"+p+"' AND purpose='FinalRelease' AND decision='ChangesRequested' LIMIT 1",'P0001')
    check('Database independently blocks release of a finally returned source',True)
    oldrun=submitted['run'];submitted=code(e,w,b,archive({'app.py':'def run():\n    return 3\n'}))[1];view=e.call(w)[1]
    check('Final return requires new quality and RD evidence after resubmission',view['qualityApproval'] is None and view['acceptanceApproval'] is None and submitted['run']!=oldrun)
    r.call(w+'/quality',{'run':submitted['run'],'expected':view['codeCounter'],'approve':True,'checkedDesign':True,'reason':'Synthetic revalidated quality after final return','majorChange':False})
    rd.call(w+'/accept',{'run':submitted['run'],'accepted':True,'scenario':'Synthetic repeated RD acceptance','observations':'Synthetic test only, not execution of uploaded program','manual':1,'repeats':0,'switches':1})
    r.call(w+'/close',{'run':submitted['run'],'reason':'Wrong final reviewer'},expected=403)
    decision=release.call(w+'/close',{'run':submitted['run'],'reason':'DEV合成最終人工核准：核對工程師基準、同來源品質及RD證據，非正式發布。'})[1]['id']
    check('Only independent final human can close after exact quality and RD evidence',e.call(w)[1]['closure']==decision)
    raw_rejected('dev-engineer',"UPDATE design.design_baseline SET confirmation_digest=repeat('0',64) WHERE project_id='"+p+"'",'42501')
    check('Engineer design history cannot be overwritten',True)
    raw_rejected('dev-engineer',"INSERT INTO design.design_baseline(project_id,id,design_version_id,design_digest,approval_id,baseline_kind,confirmed_by,confirmed_at,confirmation_digest) SELECT project_id,'"+str(uuid.uuid4())+"',design_version_id,design_digest,NULL,baseline_kind,'dev-reviewer',confirmed_at,confirmation_digest FROM design.design_baseline WHERE project_id='"+p+"' AND id='"+b+"'",'P0001')
    check('Database rejects a forged engineering confirmer',True)
    raw_rejected('dev-engineer',"INSERT INTO design.design_baseline(project_id,id,design_version_id,design_digest,approval_id,baseline_kind,confirmed_by,confirmed_at,confirmation_digest) SELECT project_id,'"+str(uuid.uuid4())+"',design_version_id,design_digest,NULL,baseline_kind,confirmed_by,confirmed_at,confirmation_digest FROM design.design_baseline WHERE project_id='"+p+"' AND id='"+b+"'",'23505')
    check('Database permits only one engineering basis per design version',True)
    # A second case exercises concurrent confirmation and major design rework.
    second=e.call('/api/work',{'text':'Synthetic local CSV processing with evolving API boundary','name':'DEV engineering rework fixture'})[1]
    sp=second['project'];si=second['intake'];sw=f'/api/work/{sp}/{si}';sl=f'/api/projects/{sp}/intakes/{si}'
    sc=lambda:e.call(sl)[1]
    def sa(action,**kw):return e.call(sw+'/preparation',{'expected':sc()['rowVersion'],'edit':{'action':action,**kw}})[1]
    sa('read');sa('draft');ss=sa('navigate',step=4);expected=sc()['rowVersion']
    actors=[Browser('dev-engineer'),Browser('dev-engineer')]
    def race(actor):
        try:return actor.call(sw+'/engineer-confirm',{'expected':expected,'confirmed':True})[0]
        except AssertionError as ex:
            assert 'received 409' in str(ex);return 409
    with ThreadPoolExecutor(max_workers=2) as pool:outcomes=list(pool.map(race,actors))
    check('Concurrent engineer confirmation freezes exactly once',sorted(outcomes)==[200,409])
    old=e.call(sw)[1]['baseline'];e.call(sw+'/begin-development',{'expected':sc()['rowVersion']})
    sr=code(e,sw,old,archive({'app.py':'def execute():\n    return 1\n'}))[1];sv=e.call(sw)[1]
    r.call(sw+'/quality',{'run':sr['run'],'expected':sv['codeCounter'],'approve':False,'checkedDesign':False,'reason':'Synthetic major API design difference','majorChange':True})
    check('Major code difference returns engineering design to a revisable version',sc()['state']=='ChangesRequested')
    code(e,sw,old,archive({'app.py':'def execute():\n    return 2\n'}),expected=409)
    e.call(sw+'/revise',{'expected':sc()['rowVersion'],'text':'Synthetic revised CSV processing; isolate a new versioned API adapter'})
    sa('read');sa('draft');sa('navigate',step=4)
    newer=e.call(sw+'/engineer-confirm',{'expected':sc()['rowVersion'],'confirmed':True})[1]['baseline']
    e.call(sw+'/begin-development',{'expected':sc()['rowVersion']})
    code(e,sw,old,archive({'app.py':'def execute():\n    return 2\n'}),expected=409)
    check('Reconfirmed changed design creates a new basis and rejects the old one',old!=newer)
    follow=code(e,sw,newer,archive({'app.py':'def execute():\n    return 4\n'}))[1];followview=e.call(sw)[1]
    r.call(sw+'/quality',{'run':follow['run'],'expected':followview['codeCounter'],'approve':False,'checkedDesign':False,'reason':'Synthetic second major design update','majorChange':True})
    prepare_fixture(e,sp,si);e.call(sw+'/submit-design',{'expected':sc()['rowVersion']});priorhistory=sc()['draft']['versions']
    e.call(sw+'/withdraw-design',{'expected':sc()['rowVersion']})
    check('Historical baselines do not block withdrawing a newer pending submission',sc()['state']=='ChangesRequested' and sc()['draft']['versions']==priorhistory and e.call(sw)[1]['baseline']==newer)
    # Withdraw a legacy submission without rewriting its frozen review version.
    third=e.call('/api/work',{'text':'Synthetic local CSV report requirement','name':'DEV legacy pending transition fixture'})[1]
    tp=third['project'];ti=third['intake'];tw=f'/api/work/{tp}/{ti}';tl=f'/api/projects/{tp}/intakes/{ti}'
    prepare_fixture(e,tp,ti);before=e.call(tl)[1]
    e.call(tw+'/submit-design',{'expected':before['rowVersion']});pending=e.call(tl)[1]
    r.call(tw+'/withdraw-design',{'expected':pending['rowVersion']},expected=403)
    e.call(tw+'/withdraw-design',{'expected':pending['rowVersion']})
    after=e.call(tl)[1]
    check('Legacy pending submission can continue without a pre-development approver',after['state']=='ChangesRequested' and after['wizardStep']==2 and after['draft']['versions']==pending['draft']['versions'])
    e.call(tw+'/preparation',{'expected':after['rowVersion'],'edit':{'action':'navigate','step':4}})
    newlegacy=e.call(tw+'/engineer-confirm',{'expected':e.call(tl)[1]['rowVersion'],'confirmed':True})[1]['baseline']
    check('Withdrawn legacy submission receives a new engineering version, not a forged approval',newlegacy and e.call(tl)[1]['state']=='EngineerConfirmed')
    (OUT/'http-results.json').write_text(json.dumps({'pass':len(checks),'fail':0,'results':checks,'case':c,'baseline':b,'closure':decision,'realAi':'NOT ENABLED','realOidc':'BLOCKED','companyPolicies':'D-01 through D-06 pending'},ensure_ascii=False,indent=2),encoding='utf-8')
    print('Wizard workflow:',len(checks),'PASS')
if __name__=='__main__':main()
