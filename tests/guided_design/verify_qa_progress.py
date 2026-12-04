"""Regression of Owner's short KM answers; synthetic cases only, no model calls."""
import sys,json
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'tests/phase1'))
from verify_http import Browser

def main():
    e=Browser('dev-engineer');o=Browser('dev-observer');results=[]
    def check(name,value):
        assert value,name
        results.append({'name':name,'status':'PASS'});print('PASS '+name,flush=True)
    c=e.call('/api/work',{'text':'做一個 KM 系統','name':'Owner短回答與未知資訊回歸（合成）'})[1]
    p=c['project'];i=c['intake'];path=f'/api/work/{p}/{i}';legacy=f'/api/projects/{p}/intakes/{i}'
    state=lambda:e.call(path+'/preparation')[1]
    def act(action,**kw):return e.call(path+'/preparation',{'expected':e.call(legacy)[1]['rowVersion'],'edit':{'action':action,**kw}})[1]
    act('read');answers={'users':'部門人員','features':'搜尋、問答、分析都要','acceptance':'不曉得'}
    act('answers',answers=answers)
    s=state();check('All three exact Owner answers persist',all(s['answers'][k]==v for k,v in answers.items()))
    check('Four-character users and three-character unknown answer are not reasked',not {'users','features','acceptance'} & {q['id'] for q in s['questions']})
    check('Unknown outcome is retained as pending',any('不曉得' in x and '待確認' in x for x in s['pendingItems']))
    s=act('draft');check('Incomplete KM information can enter an initial draft',s['step']==3 and len(s['designText'])>0 and len(s['proposalIds'])>0)
    check('Draft explicitly identifies local rules, uncertainty and pending facts','本機規則整理' in s['designText'] and '不曉得' in s['designText'] and '尚未提供' in s['designText'] and len(s['approvalBlockers'])>0)
    check('Initial draft never approves or submits itself',not s['ready'] and not s['confirmed'] and e.call(legacy)[1]['state']=='Draft' and e.call(path)[1]['baseline'] is None)
    e.call(path+'/preparation',{'expected':e.call(legacy)[1]['rowVersion'],'edit':{'action':'confirm','confirm':True}},expected=400)
    e.call(path+'/submit-design',{'expected':e.call(legacy)[1]['rowVersion']},expected=400)
    check('Unresolved validation still blocks formal confirmation and submission',e.call(legacy)[1]['state']=='Draft')
    for answer in ('不知道','尚未決定','請提供建議','不曉得'):
        act('answers',answers={'acceptance':answer})
        current=state();assert current['answers']['acceptance']==answer and 'acceptance' not in {q['id'] for q in current['questions']}
        assert any(answer in x for x in current['pendingItems'])
    check('All four uncertainty answers save without repeated questions',True)
    s=act('draft',answers={'users':'部門人員','features':'搜尋、問答、分析都要','acceptance':'不曉得'})
    again=Browser('dev-engineer').call(path+'/preparation')[1]
    check('Returning preserves exact answers and the draft step',again['answers']==s['answers'] and again['step']==3 and again['designText']==s['designText'])
    viewed=act('draft',answers=answers)
    check('Viewing an unchanged draft preserves edits and selected modules',viewed['designText']==s['designText'] and viewed['proposalIds']==s['proposalIds'])
    o.call(path+'/preparation',expected=403);check('Cross-project unauthorized access remains denied',True)
    minimal=e.call('/api/work',{'text':'做一個 KM 系統','name':'文字即可初稿回歸（合成）'})[1];mp=minimal['project'];mi=minimal['intake'];ml=f'/api/projects/{mp}/intakes/{mi}';mw=f'/api/work/{mp}/{mi}'
    draft=e.call(mw+'/preparation',{'expected':e.call(ml)[1]['rowVersion'],'edit':{'action':'draft'}})[1]
    check('Basic text alone can draft without pretending documents were read',draft['step']==3 and not draft['readCompleted'] and not draft['ready'] and all(x['status']=='Uploaded' for x in draft['documents']))
    e.call(mw+'/submit-design',{'expected':e.call(ml)[1]['rowVersion']},expected=400)
    check('Unparsed source and missing facts cannot reach formal review',e.call(ml)[1]['state']=='Draft' and len(draft['approvalBlockers'])>0)
    out=ROOT/'artifacts/verification/qa-progress';out.mkdir(parents=True,exist_ok=True)
    (out/'http-results.json').write_text(json.dumps({'pass':len(results),'fail':0,'results':results,'ownerCase':c,'realAi':'NOT ENABLED','formalApproval':'NOT GRANTED'},ensure_ascii=False,indent=2),encoding='utf-8')
    print('QA progression:',len(results),'PASS')
if __name__=='__main__':main()
