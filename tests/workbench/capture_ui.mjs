// Built-in Node APIs + installed Chrome CDP only. No browser packages or extensions.
import {spawn} from 'node:child_process';
import {readFile,writeFile,mkdir,stat} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';
const root=process.cwd(),base='http://127.0.0.1:5080';
const out=path.join(root,'artifacts/verification/workbench/screenshots');await mkdir(out,{recursive:true});
const fixtures=JSON.parse(await readFile(path.join(root,'artifacts/verification/workbench/flow-results.json'),'utf8'));
const profile=path.join(root,'artifacts/local-secrets/postgres-dev','workbench-browser-'+randomUUID());await mkdir(profile);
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
 async function evaluate(expression){const result=await send('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});if(result.exceptionDetails)throw Error('Browser operation failed');return result.result?.value;}
 async function until(expression){for(let n=0;n<100;n++){try{if(await evaluate(expression))return;}catch{}await pause(120);}throw Error('Expected browser page state did not arrive');}
 async function navigate(route){await send('Page.navigate',{url:base+route});await until(`location.pathname===${JSON.stringify(route.split('?')[0])}&&document.readyState==='complete'&&!!document.querySelector('main')`);await pause(150);}
 async function login(subject){await navigate('/dev');await evaluate(`(async()=>{const f=document.querySelector('form[action="/dev/sign-in"]');const d=new FormData(f);d.set('subject',${JSON.stringify(subject)});const r=await fetch(f.action,{method:'POST',body:d,credentials:'same-origin'});if(!r.ok)throw Error('login');return true;})()`);operations.push('Real CSRF-protected DEV sign-in: '+subject);}
 async function screenshot(name,heading){
  if(heading){await evaluate(`(()=>{const h=Array.from(document.querySelectorAll('h2')).find(x=>x.textContent.includes(${JSON.stringify(heading)}));if(!h)throw Error('heading');h.closest('section').scrollIntoView();window.scrollBy(0,-138);})()`);}else await evaluate('window.scrollTo(0,0)');
  await pause(180);const shot=await send('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});const bytes=Buffer.from(shot.data,'base64');await writeFile(path.join(out,name),bytes);
  evidence.push({file:name,url:await evaluate('location.href'),sha256:createHash('sha256').update(bytes).digest('hex'),width:1440,height:1050});console.log('Captured '+name);
 }
 await send('Page.enable');await send('Runtime.enable');await send('DOM.enable');await send('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
 await login('dev-engineer');await navigate('/');await screenshot('01-engineer-home.png');await screenshot('02-live-workflow-board.png','一般流程看板');
 await navigate('/work/new');
 await evaluate(`document.querySelector('textarea[name="text"]').value='讀取CSV量測檔，自動檢查欄位並產生日報表，減少人工重複貼上；格式不符時保留原檔並提示原因。';document.querySelector('input[name="name"]').value='量測資料日報｜瀏覽器操作驗收';`);
 await screenshot('03-new-requirement.png');await evaluate(`document.querySelector('form[action="/work-actions/start"]').requestSubmit()`);
 await until(`location.pathname.startsWith('/work/')&&location.pathname.split('/').length===4&&document.readyState==='complete'&&!!document.querySelector('form[action="/work-actions/analyze"]')`);
 const browserRoute=await evaluate('location.pathname');operations.push('Created project and requirement using the actual rendered form');
 await evaluate(`document.querySelector('form[action="/work-actions/analyze"]').requestSubmit()`);await until(`!!document.querySelector('form[action="/work-actions/submit-design"]')&&document.readyState==='complete'`);
 await screenshot('04-contextual-design-preparation.png','開發前設計建議');operations.push('Ran contextual preflight using the actual rendered form; real AI explicitly unavailable');
 await evaluate(`document.querySelector('form[action="/work-actions/submit-design"]').requestSubmit()`);await until(`document.body.innerText.includes('設計待確認')&&!document.querySelector('form[action="/work-actions/submit-design"]')`);
 await login('dev-reviewer');await navigate(browserRoute);await screenshot('05-independent-design-confirmation.png','開發前設計建議');
 await evaluate(`(()=>{const f=document.querySelector('form[action="/work-actions/design-decision"]');f.querySelector('textarea').value='DEV瀏覽器合成驗證：人工確認需求、介面與復原，非公司政策批准。';f.requestSubmit(f.querySelector('button[value="approve"]'));})()`);
 await until(`document.body.innerText.includes('開發依據已準備')&&!document.querySelector('form[action="/work-actions/design-decision"]')`);operations.push('Independent reviewer confirmed the exact design using the rendered form');
 await login('dev-engineer');await navigate(browserRoute);
 const sourceUrl=`/api/work/${fixtures.main.project}/${fixtures.main.intake}/source/${fixtures.main.run}`;
 const source=await evaluate(`(async()=>{const r=await fetch(${JSON.stringify(sourceUrl)});if(!r.ok)throw Error('source');return Array.from(new Uint8Array(await r.arrayBuffer()));})()`);
 const sourceFile=path.join(profile,'synthetic-source.zip');await writeFile(sourceFile,Buffer.from(source));
 const document=await send('DOM.getDocument');const input=await send('DOM.querySelector',{nodeId:document.root.nodeId,selector:'form[action="/work-actions/code"] input[name="code"]'});
 await send('DOM.setFileInputFiles',{nodeId:input.nodeId,files:[sourceFile]});
 await evaluate(`(()=>{const f=document.querySelector('form[action="/work-actions/code"]');f.querySelector('[name="instructions"]').value='DEV瀏覽器操作驗證；只讀取來源，不執行提交程式。';f.querySelector('[name="tests"]').value='合成測試紀錄，用於驗證送審操作，不代表平台已執行來源或DUT。';})()`);
 await screenshot('06-code-submission.png','完成開發後');await evaluate(`document.querySelector('form[action="/work-actions/code"]').requestSubmit()`);
 await until(`!!document.querySelector('#quality-report')&&!document.querySelector('form[action="/work-actions/code"]')`);await screenshot('07-controlled-static-review.png','程式審查結果');operations.push('Uploaded controlled ZIP using actual browser file input and form; no uploaded source executed');
 await login('dev-reviewer');await navigate(browserRoute);
 await evaluate(`(()=>{const f=document.querySelector('form[action="/work-actions/quality"]');f.querySelector('[name="reason"]').value='瀏覽器合成流程測試：請補充格式錯誤與空值的測試證據。';f.requestSubmit(f.querySelector('button[value="return"]'));})()`);
 await until(`document.body.innerText.includes('程式需要修正')&&!document.querySelector('form[action="/work-actions/quality"]')`);await screenshot('08-human-quality-return.png');operations.push('Returned code with human corrective feedback using the rendered form');
 await login('dev-engineer');await navigate(`/work/${fixtures.screenshots.mustFix.project}/${fixtures.screenshots.mustFix.intake}`);await screenshot('09-evidence-and-required-correction.png','程式審查結果');
 await login('dev-release');await navigate(`/work/${fixtures.main.project}/${fixtures.main.intake}`);await screenshot('10-authorized-dev-closure.png','本案件已完成 DEV 結案');
 const health=await(await fetch(base+'/health')).json();await writeFile(path.join(out,'manifest.json'),JSON.stringify({runtimeSha:health.runtimeSha,browser:'Installed Google Chrome / actual headless CDP',captures:evidence,browserOperations:operations,browserCreatedCase:browserRoute,realAi:'NOT ENABLED',realOidc:'BLOCKED',companyPolicies:'Pending human approval'},null,2));
 console.log('Real browser operations and '+evidence.length+' screenshots completed. Runtime SHA '+health.runtimeSha);
 await send('Browser.close').catch(()=>{});
}catch(error){if(ws&&ws.readyState===1){const id=++counter;ws.send(JSON.stringify({id,method:'Runtime.evaluate',params:{expression:'JSON.stringify({url:location.href,text:document.body.innerText.slice(0,1600)})',returnByValue:true}}));await new Promise(resolve=>{ws.addEventListener('message',event=>{const m=JSON.parse(event.data);if(m.id===id){console.log(m.result?.result?.value);resolve();}});setTimeout(resolve,2000);});}throw error;
}finally{if(ws)ws.close();if(child.exitCode===null)child.kill();}
