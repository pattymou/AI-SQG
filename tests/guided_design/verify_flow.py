"""Real DEV HTTP tests with synthetic documents only. Never call a model."""
from pathlib import Path
import sys,json,io,zipfile,uuid
ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'tests/phase1'))
from verify_http import Browser
OUT=ROOT/'artifacts/verification/guided-design';OUT.mkdir(parents=True,exist_ok=True)
ANSWERS={'users':'RD工程師查詢知識文件，主管維護內容。','data':'資料來源為內部Word與PDF文件，由維護者每週上傳更新並保留版本。','features':'第一版需要授權文件搜尋與來源呈現，不需要自動問答。','security':'依專案成員權限讀取，不得跨專案；敏感文件只在核准本機DEV。','integration':'第一版不連接既有系統或外部API。','acceptance':'驗收成功範例：找到可見文件及版本；錯誤格式不寫入並提示原因。'}

def prepare(browser,p,i,selected=None):
    path=f'/api/work/{p}/{i}/preparation';legacy=f'/api/projects/{p}/intakes/{i}'
    def act(action,**kw):return browser.call(path,{'expected':browser.call(legacy)[1]['rowVersion'],'edit':{'action':action,**kw}})[1]
    state=act('read')
    notes={x['id']:'DEV合成文件已由測試提供者核對：輸入文件後檢查格式，成功顯示結果，失敗保留原因。圖片語意不是AI辨識。' for x in state['documents'] if x['status']!='ReadSuccess'}
    act('answers',answers=ANSWERS,documentNotes=notes)
    state=act('draft')
    if selected:state=act('save',designText=state['designText'],proposalIds=selected)
    return act('confirm',confirm=True)

def pdf(text=None):
    stream=b'20 650 120 60 re S 200 650 120 60 re S 380 650 120 60 re S 140 680 m 200 680 l S 320 680 m 380 680 l S' if text is None else b'BT /F1 12 Tf 20 700 Td ('+text.encode('ascii')+b') Tj ET'
    objs=[b'<< /Type /Catalog /Pages 2 0 R >>',b'<< /Type /Pages /Kids [3 0 R] /Count 1 >>',b'<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',b'<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',b'<< /Length '+str(len(stream)).encode()+b' >>\nstream\n'+stream+b'\nendstream']
    out=b'%PDF-1.4\n';offsets=[0]
    for n,obj in enumerate(objs,1):offsets.append(len(out));out+=str(n).encode()+b' 0 obj\n'+obj+b'\nendobj\n'
    start=len(out);out+=b'xref\n0 6\n0000000000 65535 f \n'+b''.join(f'{o:010} 00000 n \n'.encode() for o in offsets[1:]);return out+b'trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n'+str(start).encode()+b'\n%%EOF'

def docx():
    out=io.BytesIO()
    with zipfile.ZipFile(out,'w',zipfile.ZIP_DEFLATED) as z:
        z.writestr('[Content_Types].xml','<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>')
        z.writestr('_rels/.rels','<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>')
        z.writestr('word/document.xml','<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>RD使用者上傳文件，每週更新，搜尋顯示來源版本。權限依專案隔離，不整合外部系統。驗收：錯誤格式保留原檔。</w:t></w:r></w:p></w:body></w:document>')
    return out.getvalue()

def main():
    e=Browser('dev-engineer');r=Browser('dev-reviewer');o=Browser('dev-observer');results=[]
    def check(name,value):assert value,name;results.append({'name':name,'status':'PASS'});print('PASS '+name,flush=True)
    c=e.call('/api/work',{'text':'我要做一個 KM 系統','name':'Gate1引導驗收｜合成KM需求'})[1];p=c['project'];i=c['intake'];path=f'/api/work/{p}/{i}';legacy=f'/api/projects/{p}/intakes/{i}'
    state=lambda:e.call(path+'/preparation')[1]
    def act(action,**kw):return e.call(path+'/preparation',{'expected':e.call(legacy)[1]['rowVersion'],'edit':{'action':action,**kw}})[1]
    check('A text-only case starts at step 1 without architecture prerequisites',state()['step']==1)
    e.call(path+'/submit-design',{'expected':e.call(legacy)[1]['rowVersion']},expected=400);check('Unanalyzed text cannot enter AwaitingHuman',e.call(legacy)[1]['state']=='Draft')
    act('read');q=state()['questions'];check('A/C KM receives contextual necessary questions',any('知識' in x['prompt'] for x in q) and {x['id'] for x in q}>={'users','data','features','security','integration'})
    v=e.call(legacy)[1]['rowVersion'];e.call(legacy+'/submit',{'expected':v,'proposalIds':[str(uuid.uuid4())]},expected=400);check('Advanced submission cannot bypass preparation',e.call(legacy)[1]['state']=='Draft')
    act('answers',answers={'users':ANSWERS['users']});check('F Partial answers persist on returning',state()['answers']['users']==ANSWERS['users'] and state()['step']==2)
    e.upload(p,i,e.call(legacy)[1]['rowVersion'],kind='Requirement',extension='.pdf',data=pdf('PDF actual text: knowledge source and version'))
    e.upload(p,i,e.call(legacy)[1]['rowVersion'],kind='Requirement',extension='.docx',data=docx())
    e.upload(p,i,e.call(legacy)[1]['rowVersion'],kind='FlowDiagram',extension='.pdf',data=pdf())
    e.upload(p,i,e.call(legacy)[1]['rowVersion'],kind='UiSketch',extension='.png',data=b'\x89PNG\r\n\x1a\nSYNTHETIC_IMAGE_NO_VISION')
    e.upload(p,i,e.call(legacy)[1]['rowVersion'],kind='Other',extension='.pdf',data=b'broken PDF synthetic')
    check('New attachment invalidates previously read inputs',not state()['readCompleted'] and not state()['ready'])
    s=act('read');docs=s['documents']
    check('B Text PDF contains actual extracted text',any('PDF actual text' in d['text'] and d['status']=='ReadSuccess' for d in docs))
    check('B Word body is actually extracted',any('每週更新' in d['text'] and d['fileName']=='synthetic.docx' for d in docs))
    check('B Scanned PDF and images stay NeedsHuman',sum(d['status']=='NeedsHuman' for d in docs)>=2)
    check('B Corrupt PDF stays ReadFailed',any(d['status']=='ReadFailed' for d in docs))
    check('B Names versions digests and unreadable limitations preserved',all(d['fileName'] and d['version']>=1 and len(d['digest'])==64 for d in docs))
    act('draft')
    e.call(path+'/preparation',{'expected':e.call(legacy)[1]['rowVersion'],'edit':{'action':'confirm','confirm':True}},expected=400)
    e.call(path+'/submit-design',{'expected':e.call(legacy)[1]['rowVersion']},expected=400)
    check('Unconfirmed files allow an initial draft but still block formal confirmation and submission',not state()['ready'] and e.call(legacy)[1]['state']=='Draft')
    act('answers',answers=ANSWERS,documentNotes={d['id']:'DEV人工核對的合成流程：上傳文件 → 驗證 → 搜尋結果；格式錯誤保留原檔。圖片未經視覺AI解析。' for d in docs if d['status']!='ReadSuccess'})
    s=act('draft');check('Evidence-based local draft names sources and limitations without claiming AI',s['proposalIds'] and 'PDF actual text' in s['designText'] and '真實AI' in s['designText'] and not s['ready'])
    print('BLOCKED D: actual model analysis unavailable; no approved model or vision endpoint',flush=True)
    s=act('save',designText=s['designText']+'\n工程師補充：錯誤回復不重複要求上傳。',proposalIds=s['proposalIds']);check('Engineer can revise and persist design',s['designText'].endswith('不重複要求上傳。'))
    act('confirm',confirm=True);check('Engineer confirmation makes ready but never approves',state()['ready'] and e.call(legacy)[1]['state']=='Draft')
    o.call(path+'/preparation',expected=403);check('Preparation preserves unauthorized project isolation',True)
    sent=e.call(path+'/submit-design',{'expected':e.call(legacy)[1]['rowVersion']})[1];check('E Only actual submission enters awaiting reviewer',e.call(legacy)[1]['state']=='AwaitingHuman')
    e.call(legacy+'/decide',{'expected':e.call(legacy)[1]['rowVersion'],'version':sent['version'],'decision':'Approved','reason':'Wrong engineer'},expected=403);check('Engineer cannot self-approve',True)
    r.call(legacy+'/decide',{'expected':e.call(legacy)[1]['rowVersion'],'version':sent['version'],'decision':'Approved','reason':'DEV人工核對文件擷取、人工轉述及設計；非公司政策批准。'})
    check('Independent approval creates frozen baseline',e.call(path)[1]['baseline'] is not None)
    export=e.call(path+'/design-file',json_result=False)[1];check('Frozen export includes guided design and source evidence','工程師補充' in export and 'PDF actual text' in export)
    extra=e.call('/api/work',{'text':'RD工程師讀取CSV資料來源並輸出報表，依專案權限，不整合外部系統。驗收為錯誤格式保留原檔。','name':'確認新鮮度與退回驗證（合成）'})[1];ep=extra['project'];ei=extra['intake'];wp=f'/api/work/{ep}/{ei}';lp=f'/api/projects/{ep}/intakes/{ei}'
    prepare(e,ep,ei);old=e.call(wp+'/preparation')[1]
    e.call(wp+'/revise',{'expected':e.call(lp)[1]['rowVersion'],'text':'改為RD讀取設備狀態，資料來源及權限需重新確認。'})
    check('Changed requirement invalidates read results and old confirmation',not e.call(wp+'/preparation')[1]['ready'] and not e.call(wp+'/preparation')[1]['readCompleted'])
    e.call(wp+'/submit-design',{'expected':e.call(lp)[1]['rowVersion']},expected=400)
    prepare(e,ep,ei);submitted=e.call(wp+'/submit-design',{'expected':e.call(lp)[1]['rowVersion']})[1]
    r.call(lp+'/decide',{'expected':e.call(lp)[1]['rowVersion'],'version':submitted['version'],'decision':'ChangesRequested','reason':'DEV合成退回：重新核對設計確認。'})
    check('Human return invalidates the prior engineering confirmation',not e.call(wp+'/preparation')[1]['ready'])
    e.call(wp+'/submit-design',{'expected':e.call(lp)[1]['rowVersion']},expected=400)
    prepare(e,ep,ei);check('Returned frozen document evidence can be reread safely',e.call(wp+'/preparation')[1]['ready'])
    payload={'pass':len(results),'fail':0,'results':results,'realAi':'BLOCKED: no approved model/vision endpoint','realOidc':'BLOCKED','case':c}
    (OUT/'http-results.json').write_text(json.dumps(payload,ensure_ascii=False,indent=2),encoding='utf-8')
    print('Guided design tests:',len(results),'PASS; actual AI D remains BLOCKED')
if __name__=='__main__':main()
