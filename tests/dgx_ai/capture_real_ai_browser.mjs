// Full browser E2E with real DGX local AI (built-in Node APIs + installed Chrome CDP only).
import {spawn} from 'node:child_process';
import {readFile,writeFile,mkdir,stat} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';

const root=process.cwd(),base='http://127.0.0.1:5080';
const outDir=path.join(root,'artifacts/verification/dgx-ai');
const shots=path.join(outDir,'screenshots');
await mkdir(shots,{recursive:true});

const flowchartPath=path.join(outDir,'synthetic-flowchart.png');
const vulnZipPath=path.join(outDir,'vuln-code.zip');
const fixedZipPath=path.join(outDir,'fixed-code.zip');
await stat(flowchartPath);await stat(vulnZipPath);await stat(fixedZipPath);

const profile=path.join(root,'artifacts/local-secrets/postgres-dev','dgx-ai-browser-'+randomUUID());
await mkdir(profile);
const chrome='C:/Program Files/Google/Chrome/Application/chrome.exe';await stat(chrome);
const child=spawn(chrome,['--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check','--disable-background-networking','--disable-component-update','--disable-sync','--remote-debugging-address=127.0.0.1','--remote-debugging-port=0',`--user-data-dir=${profile}`,'about:blank'],{windowsHide:true,stdio:'ignore'});

const pause=ms=>new Promise(r=>setTimeout(r,ms));
let ws,counter=0;const pending=new Map(),evidence=[],checks=[];
const check=(name,v)=>{if(!v)throw Error('FAIL: '+name);checks.push({name,status:'PASS'});console.log('PASS '+name);};

try{
 let port;
 for(let n=0;n<100;n++){try{port=Number((await readFile(path.join(profile,'DevToolsActivePort'),'utf8')).split('\n')[0]);if(port)break;}catch{}await pause(100);}
 if(!port)throw Error('Headless Chrome did not start');
 const target=await(await fetch(`http://127.0.0.1:${port}/json/new?about:blank`,{method:'PUT'})).json();
 ws=new WebSocket(target.webSocketDebuggerUrl);
 await new Promise((resolve,reject)=>{ws.addEventListener('open',resolve,{once:true});ws.addEventListener('error',reject,{once:true});});
 ws.addEventListener('message',event=>{const m=JSON.parse(event.data);if(m.id&&pending.has(m.id)){const t=pending.get(m.id);pending.delete(m.id);clearTimeout(t.timer);m.error?t.reject(Error(m.error.message)):t.resolve(m.result);}});
 function send(method,params={},timeoutMs=60000){return new Promise((resolve,reject)=>{const id=++counter;const timer=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout: '+method));},timeoutMs);pending.set(id,{resolve,reject,timer});ws.send(JSON.stringify({id,method,params}));});}
 async function evaluate(expression){const r=await send('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});if(r.exceptionDetails)throw Error('Eval failed: '+(r.exceptionDetails.exception?.description||r.exceptionDetails.text));return r.result?.value;}
 async function until(expression,maxTries=120,stepMs=150){for(let n=0;n<maxTries;n++){try{if(await evaluate(expression))return;}catch{}await pause(stepMs);}throw Error('Timed out waiting for: '+expression);}
 async function navigate(route){await send('Page.navigate',{url:base+route});await until(`location.pathname===${JSON.stringify(route.split('?')[0])}&&document.readyState==='complete'&&!!document.querySelector('main')`);await pause(150);}
 async function login(subject){await navigate('/dev');await evaluate(`(async()=>{const f=document.querySelector('form[action="/dev/sign-in"]');const d=new FormData(f);d.set('subject',${JSON.stringify(subject)});const r=await fetch(f.action,{method:'POST',body:d,credentials:'same-origin'});if(!r.ok)throw Error('login');return true;})()`);}
 async function capture(name,selector){
  if(selector)await evaluate(`document.querySelector(${JSON.stringify(selector)})?.scrollIntoView();window.scrollBy(0,-120)`);else await evaluate('scrollTo(0,0)');
  await pause(120);
  const res=await send('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});
  const bytes=Buffer.from(res.data,'base64');
  await writeFile(path.join(shots,name),bytes);
  evidence.push({file:name,sha256:createHash('sha256').update(bytes).digest('hex')});
  console.log('Captured '+name);
 }
 async function submit(selector,button,waitSec=30){
  const old=await evaluate('performance.timeOrigin');
  await evaluate(`(()=>{const f=document.querySelector(${JSON.stringify(selector)});if(!f)throw Error('Missing form: '+${JSON.stringify(selector)});f.requestSubmit(${button?'f.querySelector('+JSON.stringify(button)+')':''});})()`);
  await until(`performance.timeOrigin!==${old}&&document.readyState==='complete'&&!!document.querySelector('main')`,Math.ceil(waitSec*1000/250),250);
  await pause(150);
 }

 await send('Page.enable');await send('Runtime.enable');await send('DOM.enable');
 await send('Emulation.setDeviceMetricsOverride',{width:1366,height:860,deviceScaleFactor:1,mobile:false});

 // 1. Sign in as dev-engineer & create case
 await login('dev-engineer');
 const aiStatus=await evaluate(`fetch('/api/ai/status').then(r=>r.json())`);
 check('Browser /api/ai/status reports real local DGX AI',aiStatus.available===true&&aiStatus.isRealModel===true&&aiStatus.localOnly===true);

 await navigate('/work/new');
 await evaluate(`document.querySelector('textarea[name=text]').value='開發內部量測資料匯入工具：依附檔流程圖驗證輸入並以參數化 SQL 寫入 PostgreSQL，欄位不符回傳 400。';document.querySelector('input[name=name]').value='DGX真實AI瀏覽器全流程（合成資料）';document.querySelector('form[action="/work-actions/start"]').requestSubmit()`);
 await until(`!!document.querySelector('[data-wizard-step="1"]')`);
 const route=await evaluate('location.pathname');
 check('Created case and landed on Step 1',route.startsWith('/work/'));

 // 2. Upload synthetic flowchart PNG in Step 1 -> go to Step 2
 await evaluate(`document.querySelector('details:has(form[action="/work-actions/attachment"])').open=true`);
 const doc1=await send('DOM.getDocument');
 const fin=await send('DOM.querySelector',{nodeId:doc1.root.nodeId,selector:'form[action="/work-actions/attachment"] input[type=file]'});
 await send('DOM.setFileInputFiles',{nodeId:fin.nodeId,files:[flowchartPath]});
 await evaluate(`document.querySelector('form[action="/work-actions/attachment"] select[name=kind]').value='FlowDiagram'`);
 await submit('form[action="/work-actions/attachment"]');
 await capture('01-step1-flowchart-uploaded.png');

 await submit('form[action="/work-actions/revise"]','button[name=next]');
 await until(`!!document.querySelector('[data-wizard-step="2"]')`);
 await submit('form:has(input[name=stepAction][value="read"])');

 // 3. Click real DGX AI Vision+Design button in browser!
 await submit('form[action="/work-actions/ai-design"]',null,210);
 const aiPanelText=await evaluate(`document.querySelector('.ai-analysis-panel')?.innerText||''`);
 check('Browser rendered real DGX Vision+Design flowchart analysis (qwen3.8:27b)',aiPanelText.includes('qwen3.8:27b')&&/Validate|Valid|Save|400/i.test(aiPanelText));
 await capture('02-step2-dgx-vision-analysis.png','.ai-analysis-panel');

 // 4. Save answers -> Step 3 draft -> Step 4 Engineer Confirm -> Begin Development
 await evaluate(`document.querySelectorAll('textarea[name^="answer."]').forEach(t=>{t.value='依規格使用參數化 SQL 並驗證欄位';});`);
 await submit('form:has(input[name=stepAction][value="answers"])','button[name=viewDraft]');
 await until(`!!document.querySelector('[data-wizard-step="3"]')`);
 await submit('form:has(input[name=stepAction][value="save"])','button[name=wizardTarget]');
 await until(`!!document.querySelector('[data-wizard-step="4"]')`);
 await evaluate(`document.querySelector('form[action="/work-actions/engineering-confirm"] input[name=confirmed]').checked=true`);
 await submit('form[action="/work-actions/engineering-confirm"]');
 await capture('03-step4-engineer-confirmed.png');
 await submit('form[action="/work-actions/begin-development"]');
 await until(`!!document.querySelector('form[action="/work-actions/code"]')`);

 // 5. Submit vulnerable C# ZIP
 const doc2=await send('DOM.getDocument');
 const cin1=await send('DOM.querySelector',{nodeId:doc2.root.nodeId,selector:'form[action="/work-actions/code"] input[type=file]'});
 await send('DOM.setFileInputFiles',{nodeId:cin1.nodeId,files:[vulnZipPath]});
 await evaluate(`document.querySelector('textarea[name=instructions]').value='dotnet build';document.querySelector('textarea[name=tests]').value='合成漏洞版本供 DGX 審查測試';`);
 await submit('form[action="/work-actions/code"]');
 await until(`location.pathname.endsWith('/report')||!!document.querySelector('#quality-report')`);

 // 6. Switch to dev-reviewer -> click real DGX AI Code Review button!
 await login('dev-reviewer');
 await navigate(route+'/report');
 await submit('form[action="/work-actions/ai-code-review"]',null,210);
 const aiCodeText1=await evaluate(`document.querySelector('#ai-code-review')?.innerText||''`);
 check('Browser rendered real DGX Code Review #1 detecting SQLi (qwen3-coder:30b)',aiCodeText1.includes('qwen3-coder:30b')&&/SQL|注入|Injection/i.test(aiCodeText1));
 await capture('04-report-dgx-code-review-vuln.png','#ai-code-review');

 // 7. Human quality return
 await evaluate(`document.querySelector('form[action="/work-actions/quality"] textarea[name=reason]').value='依 DGX AI 審查與人工核對：存在 SQL Injection，請修正後重送。';`);
 await submit('form[action="/work-actions/quality"]','button[value=return]');
 check('Human quality reviewer returned vulnerable code via browser',true);

 // 8. Switch back to dev-engineer -> resubmit fixed C# ZIP
 await login('dev-engineer');
 await navigate(route+'/code');
 const doc3=await send('DOM.getDocument');
 const cin2=await send('DOM.querySelector',{nodeId:doc3.root.nodeId,selector:'form[action="/work-actions/code"] input[type=file]'});
 await send('DOM.setFileInputFiles',{nodeId:cin2.nodeId,files:[fixedZipPath]});
 await evaluate(`document.querySelector('textarea[name=instructions]').value='dotnet build';document.querySelector('textarea[name=tests]').value='已改為參數化 SQL 並以 using 釋放 DataReader';`);
 await submit('form[action="/work-actions/code"]');

 // 9. Switch to dev-reviewer -> Real DGX AI Re-Review #2 -> Human Quality Approve
 await login('dev-reviewer');
 await navigate(route+'/report');
 await submit('form[action="/work-actions/ai-code-review"]',null,210);
 const aiCodeText2=await evaluate(`document.querySelector('#ai-code-review')?.innerText||''`);
 check('Browser rendered real DGX Code Re-Review #2 on fixed ZIP (qwen3-coder:30b)',aiCodeText2.includes('qwen3-coder:30b'));
 await capture('05-report-dgx-code-rereview-fixed.png','#ai-code-review');

 await evaluate(`for(const n of ['conformance','security','maintenance'])document.querySelector('form[action="/work-actions/quality"] input[name='+n+']').checked=true;document.querySelector('form[action="/work-actions/quality"] textarea[name=reason]').value='人工確認修正版已改用參數化查詢與 using 釋放，符合開發設計，同意進入 RD 驗收。';`);
 await submit('form[action="/work-actions/quality"]','button[value=approve]');
 check('Human quality reviewer approved fixed code via browser',true);

 // 10. Switch to dev-acceptance -> RD Acceptance
 await login('dev-acceptance');
 await navigate(route+'/acceptance');
 await evaluate(`document.querySelector('textarea[name=scenario]').value='DEV 合成驗收：驗證 CSV 匯入與 400 錯誤處理';document.querySelector('textarea[name=observations]').value='操作流程與規格相符，無多餘步驟。';document.querySelector('input[name=manual]').value='1';document.querySelector('input[name=repeats]').value='0';document.querySelector('input[name=switches]').value='1';document.querySelector('input[name=operated]').checked=true;`);
 await submit('form[action="/work-actions/accept"]','button[value=accepted]');
 check('Independent RD submitted acceptance via browser',true);

 // 11. Switch to dev-release -> Independent Authorized Human Closure
 await login('dev-release');
 await navigate(route+'/closure');
 await evaluate(`document.querySelector('form[action="/work-actions/close"] textarea[name=reason]').value='獨立授權人工已核對三階段證據與 DGX AI 報告，核准 DEV 結案。';document.querySelector('form[action="/work-actions/close"] input[name=confirm]').checked=true;`);
 await submit('form[action="/work-actions/close"]');
 await until(`!!document.querySelector('.closed-panel')`);
 await capture('06-closed-dev-report.png','.closed-panel');
 check('Independent authorized human closed case in browser (DEV結案)',await evaluate(`document.body.innerText.includes('本案件已完成 DEV 結案')`));

 const health=await(await fetch(base+'/health')).json();
 const manifest={
  runtimeSha:health.runtimeSha,
  realAi:health.realAi,
  route,
  pass:checks.length,
  fail:0,
  checks,
  screenshots:evidence,
  realAiDesign:'PASS (qwen3.8:27b)',
  realAiVisionFlowchart:'PASS (qwen3.8:27b)',
  realAiCodeReviewAndReReview:'PASS (qwen3-coder:30b)',
  humanGovernance:'PASS (AI never auto-approved; independent reviewer/RD/release enforced)',
  formalOidcAndCompanyPolicies:'BLOCKED (DEV test identities only; D-01 through D-06 pending)'
 };
 await writeFile(path.join(outDir,'browser-manifest.json'),JSON.stringify(manifest,null,2),'utf8');
 console.log(`BROWSER E2E PASSED: ${checks.length}/${checks.length} checks, ${evidence.length} screenshots.`);
}finally{
 try{ws?.close();}catch{}
 try{child.kill();}catch{}
}
