// Built-in Node APIs + installed Chrome CDP only. No browser packages or extensions.
import {spawn} from 'node:child_process';
import {readFile,writeFile,mkdir,stat} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';
const root=process.cwd(),base='http://127.0.0.1:5080';
const out=path.join(root,'artifacts/verification/qa-progress/screenshots');await mkdir(out,{recursive:true});

const profile=path.join(root,'artifacts/local-secrets/postgres-dev','qa-progress-browser-'+randomUUID());await mkdir(profile);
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
 const route=await newCase('做一個 KM 系統','KM短回答操作回歸（合成）');const api='/api'+route;
 const read=()=>evaluate(`fetch(${JSON.stringify(api+'/preparation')}).then(r=>r.json())`);
 const checks=[];const check=(name,condition)=>{if(!condition)throw Error(name);checks.push({name,status:'PASS'});console.log('PASS '+name);};
 await stageAction('read');
 await evaluate(`document.querySelector('textarea[name="answer.users"]').value='部門人員';document.querySelector('textarea[name="answer.features"]').value='搜尋、問答、分析都要';document.querySelector('textarea[name="answer.data"]').value='不知道';`);
 await capture('01-short-owner-answers.png','#gate1-step-2');await stageAction('answers');
 let state=await read();check('Short saved users and features are not reasked',state.answers.users==='部門人員'&&state.answers.features==='搜尋、問答、分析都要'&&!state.questions.some(q=>['users','features','data'].includes(q.id)));
 await capture('02-next-distinct-questions.png','#gate1-step-2');
 await evaluate(`document.querySelector('textarea[name="answer.security"]').value='尚未決定';document.querySelector('textarea[name="answer.integration"]').value='請提供建議';document.querySelector('textarea[name="answer.acceptance"]').value='不曉得';`);await stageAction('answers');
 state=await read();check('Every supplied answer persists and no question is repeated',state.questions.length===0&&state.answers.acceptance==='不曉得'&&state.answers.security==='尚未決定'&&state.answers.integration==='請提供建議');
 await evaluate(`document.querySelectorAll('details').forEach(d=>d.open=true)`);await capture('03-saved-answers-without-repeat.png','#gate1-step-2');
 await stageAction('draft');state=await read();
 check('View initial draft advances to step 3 with unresolved facts',state.step===3&&state.designText.includes('本機規則整理')&&state.pendingItems.some(x=>x.includes('不曉得'))&&state.approvalBlockers.length>0);
 check('Formal submission and confirmation are absent from an unresolved draft',!state.ready&&!state.confirmed&&!await evaluate(`!!document.querySelector('form[action="/work-actions/submit-design"],form:has(input[name=stepAction][value="confirm"])')`));
 await capture('04-initial-draft-and-pending-items.png','#gate1-step-3');
 await evaluate(`document.querySelector('a.button-link[href$="#gate1-step-2"]').click()`);await until(`location.pathname===${JSON.stringify(route)}&&document.readyState==='complete'&&!!document.querySelector('textarea[name="answer.users"]')`);await evaluate(`document.querySelectorAll('details').forEach(d=>d.open=true)`);
 check('Return to supplement retains the exact Owner input',await evaluate(`document.querySelector('textarea[name="answer.users"]').value==='部門人員'&&document.querySelector('textarea[name="answer.acceptance"]').value==='不曉得'`));
 await capture('05-return-to-saved-requirements.png','#gate1-step-2');
 const ids=state.proposalIds.join(',');const narrative=state.designText;await stageAction('draft');state=await read();
 check('Repeated viewing preserves the existing draft and does not duplicate modules',state.proposalIds.join(',')===ids&&state.designText===narrative);
 await navigate(route);state=await read();check('Reload continues the draft without asking again',state.step===3&&state.questions.length===0&&state.answers.acceptance==='不曉得');
 await capture('06-resumed-draft-unapproved.png','#gate1-step-3');
 const health=await(await fetch(base+'/health')).json();await writeFile(path.join(out,'manifest.json'),JSON.stringify({runtimeSha:health.runtimeSha,browser:'Installed Chrome / actual forms / 1366x900 / 100%',checks,pass:checks.length,fail:0,ownerCase:route,screenshots:evidence,realAi:'NOT ENABLED',formalApproval:'NOT GRANTED',businessData:'Synthetic test case only'},null,2));await send('Browser.close').catch(()=>{});
}catch(error){console.log('Browser QA failure: '+error.message);throw error;}
finally{if(ws)ws.close();if(child.exitCode===null)child.kill();}
