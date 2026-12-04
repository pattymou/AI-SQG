// Built-in Node APIs + installed Chrome CDP only. No browser packages or extensions.
import {spawn} from 'node:child_process';
import {readFile,writeFile,mkdir,stat} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';
const root=process.cwd(),base='http://127.0.0.1:5080';
const out=path.join(root,'artifacts/verification/full-flow/screenshots');await mkdir(out,{recursive:true});

const profile=path.join(root,'artifacts/local-secrets/postgres-dev','full-flow-browser-'+randomUUID());await mkdir(profile);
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
  const copies=evidence.filter(x=>x.originalName===name).length;if(copies)name=name.replace('.png','-'+(copies+1)+'.png');
  if(section)await evaluate(`document.querySelector(${JSON.stringify(section)}).scrollIntoView();window.scrollBy(0,-145)`);else await evaluate('scrollTo(0,0)');
  await pause(100);const result=await send('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});const bytes=Buffer.from(result.data,'base64');await writeFile(path.join(out,name),bytes);evidence.push({file:name,originalName:name.replace(/-\d+\.png$/,'.png'),sha256:createHash('sha256').update(bytes).digest('hex')});console.log('Captured '+name);
 }
 async function version(){return await evaluate(`Number(document.querySelector('input[name=expected]')?.value||0)`);}
 async function submit(selector,button){const old=await evaluate('performance.timeOrigin');await evaluate(`(()=>{const f=document.querySelector(${JSON.stringify(selector)});f.requestSubmit(${button?'f.querySelector('+JSON.stringify(button)+')':''});})()`);await until(`performance.timeOrigin!==${old}&&document.readyState==='complete'&&!!document.querySelector('main')`);await pause(100);}
 async function stageAction(action){if(action==='draft'&&!await evaluate(`!!document.querySelector('form:has(input[name=stepAction][value="draft"])')`))await submit('form:has(input[name=stepAction][value="answers"])','button[name=viewDraft]');else await submit(`form:has(input[name=stepAction][value="${action}"])`);}

 await send('Page.enable');await send('Runtime.enable');await send('DOM.enable');await send('Emulation.setDeviceMetricsOverride',{width:1366,height:768,deviceScaleFactor:1,mobile:false});
 await login('dev-engineer');await navigate('/work/new');
 await evaluate(`document.querySelector('textarea[name=text]').value='做一個 KM 系統';document.querySelector('input[name=name]').value='Wizard瀏覽器驗收（合成資料）';document.querySelector('form[action="/work-actions/start"]').requestSubmit()`);
 await until(`!!document.querySelector('[data-wizard-step="1"]')`);
 const route=await evaluate('location.pathname'),api='/api'+route,checks=[];
 const check=(name,v)=>{if(!v)throw Error(name);checks.push({name,status:'PASS'});console.log('PASS '+name);};
 async function step(n){await until(`!!document.querySelector('[data-wizard-step="${n}"]')&&document.readyState==='complete'`);check('One page, one step, matching progress '+n,await evaluate(`document.querySelectorAll('[data-wizard-step]').length===1&&document.querySelector('[data-current-step]').dataset.currentStep==='${n}'&&getComputedStyle(document.querySelector('.wizard-progress button.current')).backgroundColor==='rgb(23, 107, 117)'&&document.documentElement.scrollWidth<=innerWidth`));}
 await step(1);await capture('01-requirement.png');
 await submit('form[action="/work-actions/revise"]','button.secondary');await step(1);check('Requirement save keeps the first step',true);
 await evaluate(`document.querySelector('details:has(form[action="/work-actions/attachment"])').open=true`);
 const dom=await send('DOM.getDocument');const file=await send('DOM.querySelector',{nodeId:dom.root.nodeId,selector:'input[type=file]'});
 await send('DOM.setFileInputFiles',{nodeId:file.nodeId,files:['ui.png','flowchart.pdf'].map(x=>path.join(root,'artifacts/local-secrets/postgres-dev/guided-fixtures',x))});
 await evaluate(`document.querySelector('select[name=kind]').value='FlowDiagram'`);
 await submit('form[action="/work-actions/attachment"]');
 const docdom=await send('DOM.getDocument');const docfile=await send('DOM.querySelector',{nodeId:docdom.root.nodeId,selector:'input[type=file]'});
 await send('DOM.setFileInputFiles',{nodeId:docfile.nodeId,files:[path.join(root,'artifacts/local-secrets/postgres-dev/guided-fixtures/requirement.pdf')]});
 await evaluate(`document.querySelector('select[name=kind]').value='Requirement'`);await submit('form[action="/work-actions/attachment"]');
 await submit('form[action="/work-actions/revise"]','button[name=next]');await step(2);
 await stageAction('read');
 const prep=await evaluate(`fetch(${JSON.stringify(api+'/preparation')}).then(r=>r.json())`);
 check('PDF actual text read; image remains unrecognized',prep.documents.some(x=>x.fileName.endsWith('.pdf')&&x.status==='ReadSuccess'&&x.text.length>0)&&prep.documents.some(x=>x.fileName.endsWith('.png')&&x.status==='NeedsHuman'&&x.text.length===0));
 check('Image not presented as parsed by AI',await evaluate(`document.querySelector('.wizard-page').innerText.includes('待人工確認')&&document.querySelector('.wizard-page').innerText.includes('真實 AI 分析尚未啟用')`));
 await evaluate(`document.querySelectorAll('details').forEach(x=>x.open=true);document.querySelectorAll('textarea[name^="answer."]').forEach(x=>x.value=x.name==='answer.users'?'部門人員':x.name==='answer.features'?'搜尋、問答、分析都要':'不曉得')`);
 await capture('02-reading-questions.png');
 await submit('form:has(input[name=stepAction][value="answers"])','button.secondary');await step(2);
 const saved=await evaluate(`fetch(${JSON.stringify(api+'/preparation')}).then(r=>r.json())`);
 check('Saved short and unknown answers are not repeatedly asked',saved.answers.users==='部門人員'&&saved.answers.data==='不曉得'&&!saved.questions.some(q=>['users','data','features'].includes(q.id)));
 await submit('form:has(input[name=stepAction][value="answers"])','button[name=viewDraft]');await step(3);await capture('03-local-draft.png');
 await evaluate(`document.querySelector('textarea[name=designText]').value+='\\n工程師補充：未知驗收條件保留待確認，不代表AI核准。'`);
 await submit('form:has(input[name=stepAction][value="save"])','button.secondary');await step(3);
 await submit('.wizard-page form[action="/work-actions/wizard"]');await step(2);
 await submit('form:has(input[name=stepAction][value="answers"])','button[name=viewDraft]');await step(3);
 check('Previous and next preserve engineer-edited design draft',await evaluate(`document.querySelector('textarea[name=designText]').value.includes('工程師補充')`));
 check('Local draft states limitations',await evaluate(`document.body.innerText.includes('非AI架構分析')&&document.body.innerText.includes('待確認')`));
 await navigate('/');await login('dev-engineer');await navigate(route);await step(3);check('Saved cursor survives leaving, signing in again and returning',true);
 await submit('form:has(input[name=stepAction][value="save"])','button[name=wizardTarget]');await step(4);await capture('04-engineer-confirm.png');
 await capture('04b-confirm-action.png','form[action="/work-actions/engineering-confirm"]');
 await evaluate(`document.querySelector('input[name=confirmed]').checked=true`);
 await submit('form[action="/work-actions/engineering-confirm"]');await step(4);await capture('05-specification-ready.png');
 await capture('05b-download-and-start.png','form[action="/work-actions/begin-development"]');
 check('Engineering confirmation permits spec without independent design approval',await evaluate(`!!document.querySelector('a[href$="/design-file"]')&&!!document.querySelector('form[action="/work-actions/begin-development"]')`));
 const spec=await evaluate(`fetch(document.querySelector('a[href$="/design-file"]').href).then(r=>r.text())`);
 await writeFile(path.join(out,'..','development-spec.md'),spec,'utf8');
 check('Download is explicit engineering DEV basis',spec.includes('ENGINEER-CONFIRMED DEV DESIGN'));
 await evaluate(`document.querySelector('form[action="/work-actions/begin-development"]').requestSubmit()`);
 await until(`!!document.querySelector('form[action="/work-actions/code"]')&&document.readyState==='complete'`);
 check('Development waiting code is reachable',!await evaluate(`!!document.querySelector('[data-wizard-step]')`));await capture('06-development-submit.png');

 async function operation(stage){await until(`document.querySelector('[data-operation-page]')?.dataset.operationPage===${JSON.stringify(stage)}&&document.readyState==='complete'`);check('Only current operation page: '+stage,await evaluate(`document.querySelectorAll('[data-operation-page]').length===1`));}
 async function source(name,expectedPage='report'){await navigate(route+'/code');await operation('code');const d=await send('DOM.getDocument');const file=await send('DOM.querySelector',{nodeId:d.root.nodeId,selector:'input[name=code]'});await send('DOM.setFileInputFiles',{nodeId:file.nodeId,files:[path.join(root,'artifacts/local-secrets/postgres-dev/full-flow-fixtures',name)]});await evaluate(`document.querySelector('textarea[name=instructions]').value='Synthetic browser QA: static bytes only, do not execute uploaded source.';document.querySelector('textarea[name=tests]').value='Synthetic workflow record; this is not DUT execution or real AI validation.'`);await submit('form[action="/work-actions/code"]');await operation(expectedPage);}
 async function quality(approve){await login('dev-reviewer');await navigate(route+'/report');await evaluate(`const f=document.querySelector('form[action="/work-actions/quality"]');f.querySelector('textarea[name=reason]').value=${JSON.stringify(approve?'Synthetic DEV human review: checked design/source/security; not AI analysis.':'Synthetic DEV return: add failure and recovery test evidence.')};f.querySelectorAll('input[type=checkbox]').forEach(x=>x.checked=${approve}&&x.name!=='major')`);await capture(approve?'12-quality-confirm.png':'10-quality-return.png','form[action="/work-actions/quality"]');await submit('form[action="/work-actions/quality"]',approve?'button[value=approve]':'button[value=return]');}
 async function rd(){await login('dev-acceptance');await navigate(route+'/acceptance');await operation('acceptance');await evaluate(`document.querySelector('textarea[name=scenario]').value='Synthetic acceptance of AI-SQG browser operation flow';document.querySelector('textarea[name=observations]').value='Observed page navigation, evidence labels and role separation in this DEV browser test. No submitted source executed.';document.querySelector('input[name=manual]').value='1';document.querySelector('input[name=repeats]').value='0';document.querySelector('input[name=switches]').value='1';document.querySelector('input[name=operated]').checked=true`);await capture('13-rd-acceptance.png','form[action="/work-actions/accept"]');await submit('form[action="/work-actions/accept"]','button[value=accepted]');await operation('closure');}
 await operation('code');await source('must-fix.zip');
 check('Must-fix issue includes concrete redacted source evidence',await evaluate(`document.querySelector('#quality-report').innerText.includes('src/normalize.py')&&document.querySelectorAll('.finding').length>0&&!document.body.innerText.includes('SYNTHETIC_ONLY_NOT_A_CREDENTIAL')`));
 await capture('08-must-fix-report.png','#quality-report');
 await capture('08b-redacted-evidence.png','.finding');
 await navigate(route+'/closure');await operation('report');check('Future closure page cannot expose an approval form',!await evaluate(`!!document.querySelector('form[action="/work-actions/close"]')`));
 await navigate('/');await navigate(route);await operation('report');check('Report state resumes from backend',true);
 await navigate(route+'/code');check('Code page does not stack review/acceptance forms',!await evaluate(`!!document.querySelector('#quality-report,form[action="/work-actions/accept"],form[action="/work-actions/close"]')`));
 await source('unsafe.zip','code');check('Rejected upload stays on submission page with an actionable error',await evaluate(`!!document.querySelector('[role=alert]')&&document.body.innerText.includes('不安全路徑')`));
 await source('revision1.zip');await capture('09-corrected-source-report.png','#quality-report');
 await quality(false);await operation('report');check('Human return shows a correction path',await evaluate(`!!document.querySelector('a[href$="/code"]')&&document.body.innerText.includes('程式需要修正')`));
 await login('dev-engineer');await source('revision2.zip');await capture('11-resubmitted-report.png','#quality-report');
 const second=await evaluate(`fetch(${JSON.stringify(api)}).then(r=>r.json())`);
 check('Review binds engineer design and fixed source',second.report.baseline===second.baseline&&second.report.designVersion&&second.report.commit);
 check('Engineer has no final approval form',!await evaluate(`!!document.querySelector('form[action="/work-actions/close"]')`));
 await quality(true);await operation('acceptance');await rd();
 await login('dev-release');await navigate(route+'/closure');await operation('closure');
 await evaluate(`document.querySelector('form[action="/work-actions/final-return"] textarea[name=reason]').value='Synthetic final return: improve recovery evidence before closure.'`);
 await capture('14-final-human-return.png','form[action="/work-actions/final-return"]');await submit('form[action="/work-actions/final-return"]');await operation('report');
 check('Final human return cannot silently become closure',await evaluate(`document.body.innerText.includes('最終人工審核已退件')&&!document.querySelector('.closed-panel')`));
 await login('dev-engineer');await source('revision3.zip');await quality(true);await rd();
 await login('dev-release');await navigate(route+'/closure');await operation('closure');
 await evaluate(`document.querySelector('form[action="/work-actions/close"] textarea[name=reason]').value='Synthetic DEV evidence only: independent final authorization of this browser workflow fixture, not company policy or Production release.';document.querySelector('input[name=confirm]').checked=true`);
 await capture('15-final-human-approval.png','form[action="/work-actions/close"]');await submit('form[action="/work-actions/close"]');await operation('completed');
 check('DEV closure persists and has no editable source or approval form',await evaluate(`!!document.querySelector('.closed-panel')&&!document.querySelector('form[action="/work-actions/code"],form[action="/work-actions/close"]')`));
 await capture('16-dev-closed.png','.closed-panel');
 await login('dev-engineer');await navigate(route);await operation('completed');
 check('Closed case resumes for engineer without reopening approvals',true);
 await navigate(route+'/report');await operation('report');await capture('17-final-report-history.png','#quality-report');
 await send('Emulation.setDeviceMetricsOverride',{width:1920,height:1080,deviceScaleFactor:1,mobile:false});await capture('18-report-wide.png');
 check('Wide screen has no horizontal overflow',await evaluate('document.documentElement.scrollWidth<=innerWidth'));
 const health=await(await fetch(base+'/health')).json();
 const ai=await evaluate(`fetch('/api/ai/status').then(r=>r.json())`);check('Real AI readiness is explicitly unavailable',!ai.available&&!ai.isRealModel);
 const final=await evaluate(`fetch(${JSON.stringify(api)}).then(r=>r.json())`);
 await writeFile(path.join(out,'manifest.json'),JSON.stringify({runtimeSha:health.runtimeSha,browser:'Installed Chrome / real forms / 1366x768 and 1920x1080 / 100%',route,checks,pass:checks.length,fail:0,screenshots:evidence,finalRun:final.report.run,closure:final.closure,ui:'PASS',documentTextParsing:'PASS',imageSemantics:'BLOCKED',realAiDesign:'BLOCKED',realAiCodeReview:'BLOCKED',formalIdentityAndGovernance:'BLOCKED',testIdentities:'Explicit DEV only; synthetic records, not real human decisions',codeExecution:'NONE',companyPolicies:'D-01 through D-06 pending'},null,2));
 await send('Browser.close').catch(()=>{});
}catch(error){console.log('Full flow browser failure: '+error.message);throw error;}
finally{if(ws)ws.close();if(child.exitCode===null)child.kill();}
