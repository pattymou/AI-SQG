// Built-in Node APIs + installed Chrome CDP only. No browser packages or extensions.
import {spawn} from 'node:child_process';
import {readFile,writeFile,mkdir,stat} from 'node:fs/promises';
import path from 'node:path';
import {randomUUID,createHash} from 'node:crypto';
const root=process.cwd(),base='http://127.0.0.1:5080';
const out=path.join(root,'artifacts/verification/readability');await mkdir(out,{recursive:true});
const fixtures=JSON.parse(await readFile(path.join(root,'artifacts/verification/workbench/flow-results.json'),'utf8'));
const previous=JSON.parse(await readFile(path.join(root,'artifacts/verification/workbench/screenshots/manifest.json'),'utf8'));
const profile=path.join(root,'artifacts/local-secrets/postgres-dev','readability-browser-'+randomUUID());await mkdir(profile);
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

 await send('Page.enable');await send('Runtime.enable');await send('DOM.enable');
 await login('dev-engineer');
 const cards=await evaluate(`fetch('/api/work').then(r=>r.json())`);
 const mutable=cards.find(c=>['需求整理中','需求待補充'].includes(c.progress));if(!mutable)throw Error('Existing mutable DEV fixture required; this check never creates business data');
 const route=c=>`/work/${c.project}/${c.intake}`;
 const cases=[['engineer-home','dev-engineer','/'],['workflow-board','dev-engineer','/'],['new-requirement','dev-engineer','/work/new'],['requirements-and-attachments','dev-engineer',route(mutable)],['design-guidance','dev-engineer',route(fixtures.screenshots.development)],['code-submission','dev-engineer',route(fixtures.screenshots.development)],['quality-report','dev-reviewer',route(fixtures.screenshots.mustFix)],['reviewer-home','dev-reviewer','/'],['release-and-history','dev-release',route(fixtures.main)],['reports','dev-engineer','/work/reports'],['module-planning','dev-engineer',route(mutable).replace('/work/','/design/')],['advanced-project','dev-engineer','/projects/'+fixtures.main.project],['advanced-home','dev-reviewer','/advanced'],['identity-form','dev-engineer','/dev']];
 const results=[];
 for(const [width,height] of [[1920,1080],[1366,768]]){
  await send('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});await send('Emulation.setPageScaleFactor',{pageScaleFactor:1});
  let role;
  for(const [name,subject,url] of cases){
   if(role!==subject){await login(subject);role=subject;}await navigate(url);
   await evaluate(`document.querySelectorAll('details').forEach(d=>d.open=true)`);
   const audit=await evaluate(`(()=>{
    const visible=e=>!!e.getClientRects().length&&getComputedStyle(e).visibility!=='hidden'&&getComputedStyle(e).display!=='none';
    const texts=Array.from(document.querySelectorAll('body *')).filter(e=>visible(e)&&Array.from(e.childNodes).some(n=>n.nodeType===3&&/[a-zA-Z0-9\\u4e00-\\u9fff]/.test(n.textContent))&&!['SCRIPT','STYLE','OPTION'].includes(e.tagName));
    const tiny=texts.filter(e=>parseFloat(getComputedStyle(e).fontSize)<14).map(e=>({tag:e.tagName,class:e.className,size:getComputedStyle(e).fontSize}));
    const controls=Array.from(document.querySelectorAll('input:not([type=hidden]):not([type=checkbox]),textarea,select,button')).filter(visible);
    const badControls=controls.filter(e=>parseFloat(getComputedStyle(e).fontSize)<16||e.tagName!=='TEXTAREA'&&e.getBoundingClientRect().height<44).map(e=>e.outerHTML.slice(0,120));
    const titles=Array.from(document.querySelectorAll('h1,h2,.case-card h4,.task-card h2,.board-column h3')).filter(visible).map(e=>({tag:e.tagName,card:e.matches('.case-card h4,.task-card h2,.board-column h3'),size:parseFloat(getComputedStyle(e).fontSize)}));
    const badTitles=titles.filter(t=>t.card?t.size!==20:t.tag==='H1'?t.size<28||t.size>30:t.size!==22);
    const rgb=s=>{const n=s.match(/[\\d.]+/g)?.map(Number);return n?.length>=3?[n[0],n[1],n[2],n[3]??1]:[0,0,0,0];};
    const blend=(a,b)=>a.slice(0,3).map((v,i)=>v*a[3]+b[i]*(1-a[3])).concat(1);
    const background=e=>{if(!e)return[255,255,255,1];const c=rgb(getComputedStyle(e).backgroundColor);return c[3]===1?c:blend(c,background(e.parentElement));};
    const lum=c=>c.slice(0,3).map(v=>{v/=255;return v<=.04045?v/12.92:((v+.055)/1.055)**2.4}).reduce((s,v,i)=>s+v*[.2126,.7152,.0722][i],0);
    const contrast=texts.map(e=>{const st=getComputedStyle(e),bg=background(e),fg=blend(rgb(st.color),bg),a=lum(bg),b=lum(fg),ratio=(Math.max(a,b)+.05)/(Math.min(a,b)+.05);return{tag:e.tagName,class:e.className,ratio:Math.round(ratio*100)/100,required:parseFloat(st.fontSize)>=24||parseFloat(st.fontSize)>=18.66&&parseInt(st.fontWeight)>=700?3:4.5};}).filter(x=>x.ratio+.01<x.required);
    const buttons=Array.from(document.querySelectorAll('button,.button-link')).filter(visible);
    const overlapping=[];for(let i=0;i<buttons.length;i++)for(let j=i+1;j<buttons.length;j++){const a=buttons[i].getBoundingClientRect(),b=buttons[j].getBoundingClientRect();if(Math.min(a.right,b.right)-Math.max(a.left,b.left)>1&&Math.min(a.bottom,b.bottom)-Math.max(a.top,b.top)>1)overlapping.push([i,j]);}
    return{minFont:Math.min(...texts.map(e=>parseFloat(getComputedStyle(e).fontSize))),textElements:texts.length,tiny,badControls,badTitles,contrast,overlapping,horizontalOverflow:document.documentElement.scrollWidth>innerWidth+1,zoom:visualViewport.scale,viewport:[innerWidth,innerHeight]};
   })()`);
   results.push({page:name,role:subject,url,width,height,...audit});
   if(audit.tiny.length||audit.badControls.length||audit.badTitles.length||audit.contrast.length||audit.overlapping.length||audit.horizontalOverflow||audit.zoom!==1)throw Error('Readability failed: '+JSON.stringify(results.at(-1)));
   if(name==='workflow-board')await evaluate(`document.querySelector('#my-cases').scrollIntoView();window.scrollBy(0,-140)`);
   if(name==='design-guidance')await evaluate(`document.querySelectorAll('h2').forEach(h=>{if(h.textContent.includes('開發前設計建議')){h.scrollIntoView();window.scrollBy(0,-140);}})`);
   if(name==='code-submission')await evaluate(`document.querySelectorAll('h2').forEach(h=>{if(h.textContent.includes('完成開發後')){h.scrollIntoView();window.scrollBy(0,-140);}})`);
   if(name==='quality-report')await evaluate(`document.querySelector('#quality-report').scrollIntoView();window.scrollBy(0,-140)`);
   if(name==='module-planning')await evaluate(`document.querySelectorAll('summary').forEach(h=>{if(h.textContent.includes('模組建議')){h.scrollIntoView();window.scrollBy(0,-140);}})`);
   await pause(100);const shot=await send('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});const bytes=Buffer.from(shot.data,'base64');const file=width+'x'+height+'-'+name+'.png';await writeFile(path.join(out,file),bytes);evidence.push({file,sha256:createHash('sha256').update(bytes).digest('hex')});console.log('PASS '+width+'x'+height+' '+name+'; min font '+audit.minFont+'px');
  }
 }
 const health=await(await fetch(base+'/health')).json();await writeFile(path.join(out,'results.json'),JSON.stringify({runtimeSha:health.runtimeSha,pass:results.length,fail:0,zoom:'100%',businessDataMutated:false,viewports:[[1920,1080],[1366,768]],results,screenshots:evidence},null,2));
 await send('Browser.close').catch(()=>{});
}catch(error){await writeFile(path.join(out,'failure.json'),JSON.stringify({error:error.message},null,2));throw error;}
finally{if(ws)ws.close();if(child.exitCode===null)child.kill();}
