// Built-in Node APIs + installed Chrome CDP only. No browser packages or extensions.
import {spawn} from 'node:child_process';
import {readFile,writeFile,mkdir,stat} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';
const root=process.cwd(),base='http://127.0.0.1:5080';
const out=path.join(root,'artifacts/verification/guided-design/screenshots');await mkdir(out,{recursive:true});

const profile=path.join(root,'artifacts/local-secrets/postgres-dev','guided-browser-'+randomUUID());await mkdir(profile);
const chrome='C:/Program Files/Google/Chrome/Application/chrome.exe';await stat(chrome);
const child=spawn(chrome,['--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check','--disable-background-networking','--disable-component-update','--disable-sync','--remote-debugging-address=127.0.0.1','--remote-debugging-port=0',`--user-data-dir=${profile}`,'about:blank'],{windowsHide:true,stdio:'ignore'});
const pause=ms=>new Promise(r=>setTimeout(r,ms));let ws,counter=0;const pending=new Map(),evidence=[],operations=[];
try{
 let port;
 for(let n=0;n<100;n++){try{port=Number((await readFile(path.join(profile,'DevToolsActivePort'),'utf8')).split('\n')[0]);if(port)break;}catch{}await pause(100);}
 if(!port)throw Error('Owned headless browser did not start');
 const target=await(await fetch(`http://127.0.0.1:${port}/json/new?about:blank`,{method:'PUT'})).json();
 ws=new WebSocket(target.webSocketDebuggerUrl);
 await new Promise((resolve,reject)=>{ws.addEventListener('open',resolve,{once:true});ws.addEventListener('error',reject,{once:true});});
 ws.addEventListener('message',event=>{const message=JSON.parse(event.data);if(message.id&&pending.has(message.id)){const task=pending.get(message.id);pending.delete(message.id);clearTimeout(task.timer);message.error?task.reject(Error(message.error.message)):task.resolve(message.result);}});
 function send(method,params={}){return new Promise((resolve,reject)=>{const id=++counter;const timer=setTimeout(()=>{pending.delete(id);reject(Error('CDP command timed out: '+method));},45000);pending.set(id,{resolve,reject,timer});ws.send(JSON.stringify({id,method,params}));});}
 async function evaluate(expression){const result=await send('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});if(result.exceptionDetails)throw Error('Browser operation failed: '+(result.exceptionDetails.exception?.description||result.exceptionDetails.text));return result.result?.value;}
 async function until(expression){for(let n=0;n<100;n++){try{if(await evaluate(expression))return;}catch{}await pause(120);}throw Error('Expected browser page state did not arrive');}
 async function navigate(route){await send('Page.navigate',{url:base+route});await until(`location.pathname===${JSON.stringify(route.split('?')[0])}&&document.readyState==='complete'&&!!document.querySelector('main')`);await pause(150);}
 async function login(subject){await navigate('/dev');await evaluate(`(async()=>{const f=document.querySelector('form[action="/dev/sign-in"]');const d=new FormData(f);d.set('subject',${JSON.stringify(subject)});const r=await fetch(f.action,{method:'POST',body:d,credentials:'same-origin'});if(!r.ok)throw Error('login');return true;})()`);operations.push('Real CSRF-protected DEV sign-in: '+subject);}
 async function capture(name,section){
  if(section)await evaluate(`document.querySelector(${JSON.stringify(section)}).scrollIntoView();window.scrollBy(0,-145)`);else await evaluate('scrollTo(0,0)');
  await pause(100);const result=await send('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});const bytes=Buffer.from(result.data,'base64');await writeFile(path.join(out,name),bytes);evidence.push({file:name,sha256:createHash('sha256').update(bytes).digest('hex')});console.log('Captured '+name);
 }
 async function version(){return await evaluate(`Number(document.querySelector('input[name=expected]')?.value||0)`);}
 async function submit(selector,button){const old=await version();await evaluate(`(()=>{const f=document.querySelector(${JSON.stringify(selector)});f.requestSubmit(${button?'f.querySelector('+JSON.stringify(button)+')':''});})()`);await until(`Number(document.querySelector('input[name=expected]')?.value)>${old}&&document.readyState==='complete'`);await pause(100);}
 async function stageAction(action){if(action==='draft'&&!await evaluate(`!!document.querySelector('form:has(input[name=stepAction][value="draft"])')`))await submit('form:has(input[name=stepAction][value="answers"])','button[name=viewDraft]');else await submit(`form:has(input[name=stepAction][value="${action}"])`);}
 async function newCase(text,name){await navigate('/work/new');await evaluate(`document.querySelector('textarea[name=text]').value=${JSON.stringify(text)};document.querySelector('input[name=name]').value=${JSON.stringify(name)};document.querySelector('form[action="/work-actions/start"]').requestSubmit()`);await until(`location.pathname.startsWith('/work/')&&location.pathname.split('/').length===4&&!!document.querySelector('#gate1-step-1')&&document.readyState==='complete'`);return await evaluate('location.pathname');}
 async function upload(files,kind){const dom=await send('DOM.getDocument');const node=await send('DOM.querySelector',{nodeId:dom.root.nodeId,selector:'form[action="/work-actions/attachment"] input[type=file]'});await send('DOM.setFileInputFiles',{nodeId:node.nodeId,files});await evaluate(`document.querySelector('form[action="/work-actions/attachment"] select[name=kind]').value=${JSON.stringify(kind)}`);await submit('form[action="/work-actions/attachment"]');}
 await send('Page.enable');await send('Runtime.enable');await send('DOM.enable');await send('Emulation.setDeviceMetricsOverride',{width:1366,height:900,deviceScaleFactor:1,mobile:false});await send('Emulation.setPageScaleFactor',{pageScaleFactor:1});
 await login('dev-engineer');
 const a=await newCase('我要做一個 KM 系統','引導式A／C／F瀏覽器驗收（合成）');
 await capture('01-A-text-only-start.png','#gate1-step-1');
 if(await evaluate(`!!document.querySelector('form[action="/work-actions/submit-design"]')`))throw Error('Premature submit exposed');
 await stageAction('read');await capture('02-A-C-specific-questions.png','#gate1-step-2');
 await evaluate(`document.querySelector('textarea[name="answer.users"]').value='RD工程師查找及維護知識文件，主管查詢來源。'`);await stageAction('answers');await navigate(a);
 if(!await evaluate(`document.querySelector('textarea[name="answer.users"]')?.value==='RD工程師查找及維護知識文件，主管查詢來源。'`))throw Error('Saved answer missing after returning');
 await capture('03-F-resume-saved-step.png','#gate1-step-2');operations.push('A/C/F: actual short KM requirement, contextual questions, partial save and return; premature submit absent');
 const b=await newCase('RD工程師上傳Word及PDF文件，每週更新資料來源，搜尋並顯示版本。依專案權限隔離，不整合既有系統。驗收為找到可見來源，錯誤格式保留原檔。','引導式B／E文件與設計驗收（合成）');
 const fixtures=path.join(root,'artifacts/local-secrets/postgres-dev/guided-fixtures');
 await upload([path.join(fixtures,'requirement.pdf'),path.join(fixtures,'requirement.docx')],'Requirement');
 await upload([path.join(fixtures,'flowchart.pdf')],'FlowDiagram');await upload([path.join(fixtures,'ui.png')],'UiSketch');
 await stageAction('read');await evaluate(`document.querySelectorAll('.document-status-list details').forEach(d=>d.open=true)`);await capture('04-B-actual-document-reading.png','.document-status-list');
 await capture('05-B-C-unrecognized-manual-review.png','#gate1-step-2');
 const api='/api'+b;
 const state=await evaluate(`fetch(${JSON.stringify(api+'/preparation')}).then(r=>r.json())`);
 if(!state.documents.some(x=>x.text.includes('PDF actual text'))||!state.documents.some(x=>x.fileName==='requirement.docx'&&x.status==='ReadSuccess')||!state.documents.some(x=>x.status==='NeedsHuman'))throw Error('Document reading evidence missing');
 await evaluate(`document.querySelectorAll('textarea[name^="document."]').forEach(t=>{t.value='人工核對的合成流程：上傳文件 → 驗證格式 → 顯示授權搜尋結果；失敗保留原檔。UI為單一輸入與結果頁，未經視覺AI辨識。';});document.querySelectorAll('input[name^="reviewed."]').forEach(c=>c.checked=true);`);
 await stageAction('answers');await stageAction('draft');await capture('06-design-and-module-draft.png','#gate1-step-3');
 await evaluate("document.querySelector('textarea[name=designText]').value+="+JSON.stringify("\n瀏覽器人工編修：錯誤復原時不重複輸入已知專案。"));await stageAction('save');
 await evaluate(`document.querySelector('input[name=confirmed]').checked=true`);await stageAction('confirm');await capture('07-E-ready-but-not-submitted.png','#gate1-step-4');
 const parts=b.split('/');const legacy=`/api/projects/${parts[2]}/intakes/${parts[3]}`;
 if((await evaluate(`fetch(${JSON.stringify(legacy)}).then(r=>r.json())`)).state!=='Draft')throw Error('Engineering confirmation incorrectly approved or submitted');
 await evaluate(`document.querySelector('form[action="/work-actions/submit-design"]').requestSubmit()`);await until(`document.readyState==='complete'&&!document.querySelector('form[action="/work-actions/submit-design"]')`);await capture('08-E-actually-awaiting-review.png');
 if((await evaluate(`fetch(${JSON.stringify(legacy)}).then(r=>r.json())`)).state!=='AwaitingHuman')throw Error('Submission not durable');operations.push('B/E: real file uploads, actual local PDF/DOCX reading, visible unrecognized diagrams, explicit human notes, editable design, confirmation then separate submission');
 await login('dev-reviewer');await navigate(b);await evaluate(`document.querySelector('form[action="/work-actions/design-decision"] textarea').value='DEV合成資料人工核對：實際文字擷取、未辨識圖像的人工轉述及設計版本，非公司政策批准。'`);
 await evaluate(`(()=>{const f=document.querySelector('form[action="/work-actions/design-decision"]');f.requestSubmit(f.querySelector('button[value=approve]'));})()`);
 await until(`document.readyState==='complete'&&!document.querySelector('form[action="/work-actions/design-decision"]')&&!!document.querySelector('.development-ready')`);await capture('09-independent-design-baseline.png');operations.push('Independent human approval form creates baseline; engineer and AI cannot approve');
 const health=await(await fetch(base+'/health')).json();await writeFile(path.join(out,'manifest.json'),JSON.stringify({runtimeSha:health.runtimeSha,browser:'Installed Chrome actual CDP / 100% scale',cases:{A:'PASS',B:'PASS',C:'PASS',D:'BLOCKED: no approved text/vision AI service',E:'PASS',F:'PASS'},operations,screenshots:evidence,caseA:a,caseB:b,realOidc:'BLOCKED',companyPolicies:'D-01 through D-06 pending'},null,2));await send('Browser.close').catch(()=>{});
}catch(error){if(ws?.readyState===1){const id=++counter;ws.send(JSON.stringify({id,method:'Runtime.evaluate',params:{expression:'JSON.stringify({url:location.href,text:document.body.innerText.slice(0,600),forms:Array.from(document.forms).map(f=>f.getAttribute("action"))})',returnByValue:true}}));await new Promise(resolve=>{ws.addEventListener('message',event=>{const result=JSON.parse(event.data);if(result.id===id){console.log(result.result?.result?.value);resolve();}});setTimeout(resolve,1500);});}console.log('Browser test failed: '+error.message);throw error;}
finally{if(ws)ws.close();if(child.exitCode===null)child.kill();}
