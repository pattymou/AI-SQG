// Built-in Node APIs + installed Chrome CDP only. No browser packages or extensions.
import {spawn} from 'node:child_process';
import {readFile,writeFile,mkdir,stat} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';
const root=process.cwd(),base='http://127.0.0.1:5080';
const out=path.join(root,'artifacts/verification/wizard/screenshots');await mkdir(out,{recursive:true});

const profile=path.join(root,'artifacts/local-secrets/postgres-dev','wizard-browser-'+randomUUID());await mkdir(profile);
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

 await send('Page.enable');await send('Runtime.enable');await send('DOM.enable');await send('Emulation.setDeviceMetricsOverride',{width:1366,height:768,deviceScaleFactor:1,mobile:false});
 await login('dev-engineer');await navigate('/work/new');
 await evaluate(`document.querySelector('textarea[name=text]').value='做一個 KM 系統';document.querySelector('input[name=name]').value='Wizard瀏覽器驗收（合成資料）';document.querySelector('form[action="/work-actions/start"]').requestSubmit()`);
 await until(`!!document.querySelector('[data-wizard-step="1"]')`);
 const route=await evaluate('location.pathname'),api='/api'+route,checks=[];
 const check=(name,v)=>{if(!v)throw Error(name);checks.push({name,status:'PASS'});console.log('PASS '+name);};
 async function step(n){await until(`!!document.querySelector('[data-wizard-step="${n}"]')&&document.readyState==='complete'`);check('One page, one step, matching progress '+n,await evaluate(`document.querySelectorAll('[data-wizard-step]').length===1&&document.querySelector('[data-current-step]').dataset.currentStep==='${n}'&&getComputedStyle(document.querySelector('.wizard-progress button.current')).backgroundColor==='rgb(23, 107, 117)'&&document.documentElement.scrollWidth<=innerWidth`));}
 await step(1);await capture('01-requirement.png');
 await evaluate(`document.querySelector('details:has(form[action="/work-actions/attachment"])').open=true`);
 const dom=await send('DOM.getDocument');const file=await send('DOM.querySelector',{nodeId:dom.root.nodeId,selector:'input[type=file]'});
 await send('DOM.setFileInputFiles',{nodeId:file.nodeId,files:[path.join(root,'artifacts/local-secrets/postgres-dev/guided-fixtures/ui.png')]});
 await evaluate(`document.querySelector('select[name=kind]').value='FlowDiagram'`);
 await submit('form[action="/work-actions/attachment"]');
 await submit('form[action="/work-actions/revise"]','button[name=next]');await step(2);
 await stageAction('read');
 check('Image not presented as parsed by AI',await evaluate(`document.querySelector('.wizard-page').innerText.includes('待人工確認')&&document.querySelector('.wizard-page').innerText.includes('真實 AI 分析尚未啟用')`));
 await evaluate(`document.querySelectorAll('details').forEach(x=>x.open=true);document.querySelectorAll('textarea[name^="answer."]').forEach(x=>x.value=x.name==='answer.users'?'部門人員':x.name==='answer.features'?'搜尋、問答、分析都要':'不曉得')`);
 await capture('02-reading-questions.png');
 await submit('form:has(input[name=stepAction][value="answers"])','button[name=viewDraft]');await step(3);await capture('03-local-draft.png');
 check('Local draft states limitations',await evaluate(`document.body.innerText.includes('非AI架構分析')&&document.body.innerText.includes('待確認')`));
 await navigate('/');await login('dev-engineer');await navigate(route);await step(3);check('Saved cursor survives leaving, signing in again and returning',true);
 await submit('form:has(input[name=stepAction][value="save"])','button[name=wizardTarget]');await step(4);await capture('04-engineer-confirm.png');
 await capture('04b-confirm-action.png','form[action="/work-actions/engineering-confirm"]');
 await evaluate(`document.querySelector('input[name=confirmed]').checked=true`);
 await submit('form[action="/work-actions/engineering-confirm"]');await step(4);await capture('05-specification-ready.png');
 await capture('05b-download-and-start.png','form[action="/work-actions/begin-development"]');
 check('Engineering confirmation permits spec without independent design approval',await evaluate(`!!document.querySelector('a[href$="/design-file"]')&&!!document.querySelector('form[action="/work-actions/begin-development"]')`));
 const spec=await evaluate(`fetch(document.querySelector('a[href$="/design-file"]').href).then(r=>r.text())`);
 check('Download is explicit engineering DEV basis',spec.includes('ENGINEER-CONFIRMED DEV DESIGN'));
 await evaluate(`document.querySelector('form[action="/work-actions/begin-development"]').requestSubmit()`);
 await until(`!!document.querySelector('form[action="/work-actions/code"]')&&document.readyState==='complete'`);
 check('Development waiting code is reachable',!await evaluate(`!!document.querySelector('[data-wizard-step]')`));await capture('06-development-submit.png');
 await send('Emulation.setDeviceMetricsOverride',{width:1920,height:1080,deviceScaleFactor:1,mobile:false});await capture('07-development-wide.png');
 const health=await(await fetch(base+'/health')).json();
 await writeFile(path.join(out,'manifest.json'),JSON.stringify({runtimeSha:health.runtimeSha,browser:'Installed Chrome CDP / actual form submissions / 100%',route,checks,pass:checks.length,fail:0,screenshots:evidence,realAi:'NOT ENABLED',OIDC:'BLOCKED',companyPolicies:'D-01 through D-06 pending'},null,2));
 await send('Browser.close').catch(()=>{});
}catch(error){console.log('Browser Wizard failure: '+error.message);throw error;}
finally{if(ws)ws.close();if(child.exitCode===null)child.kill();}
