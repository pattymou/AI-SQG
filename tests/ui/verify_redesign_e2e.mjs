// Comprehensive Chrome CDP E2E & Visual Audit for AI-SQG UI/UX Redesign (with real DGX local AI).
import { spawn } from 'node:child_process';
import { readFile, writeFile, mkdir, stat, rm } from 'node:fs/promises';
import path from 'node:path';
import { randomUUID, createHash } from 'node:crypto';

const root = process.cwd();
const base = 'http://127.0.0.1:5080';
const dgxDir = path.join(root, 'artifacts/verification/dgx-ai');
const outDir = path.join(root, 'artifacts/verification/ui-redesign');
const shots = path.join(outDir, 'screenshots');
await mkdir(shots, { recursive: true });

const flowchartPath = path.join(dgxDir, 'synthetic-flowchart.png');
const vulnZipPath = path.join(dgxDir, 'vuln-code.zip');
const fixedZipPath = path.join(dgxDir, 'fixed-code.zip');
await stat(flowchartPath);
await stat(vulnZipPath);
await stat(fixedZipPath);

const profile = path.join(root, 'artifacts/local-secrets/postgres-dev', 'ui-redesign-' + randomUUID());
await mkdir(profile, { recursive: true });
const chrome = 'C:/Program Files/Google/Chrome/Application/chrome.exe';
await stat(chrome);
const child = spawn(
  chrome,
  [
    '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
    '--disable-background-networking', '--disable-component-update', '--disable-sync',
    '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=0',
    `--user-data-dir=${profile}`, 'about:blank'
  ],
  { windowsHide: true, stdio: 'ignore' }
);

const pause = ms => new Promise(r => setTimeout(r, ms));
let ws, counter = 0;
const pending = new Map();
const consoleErrors = [];
const evidence = [];
const checks = [];
const check = (name, ok, detail = '') => {
  if (!ok) throw Error(`FAIL: ${name} ${detail}`);
  checks.push({ name, status: 'PASS', detail });
  console.log(`PASS ${name}${detail ? ' — ' + detail : ''}`);
};

try {
  let port;
  for (let n = 0; n < 100; n++) {
    try { port = Number((await readFile(path.join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); if (port) break; } catch {}
    await pause(100);
  }
  if (!port) throw Error('Headless Chrome did not start');

  const target = await (await fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' })).json();
  ws = new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { ws.addEventListener('open', resolve, { once: true }); ws.addEventListener('error', reject, { once: true }); });
  ws.addEventListener('message', event => {
    const m = JSON.parse(event.data);
    if (m.method === 'Log.entryAdded' && m.params?.entry?.level === 'error') {
      consoleErrors.push(m.params.entry.text);
    }
    if (m.method === 'Runtime.consoleAPICalled' && m.params?.type === 'error') {
      consoleErrors.push(m.params.args?.map(a => a.value || a.description).join(' ') || 'console.error');
    }
    if (m.id && pending.has(m.id)) {
      const t = pending.get(m.id);
      pending.delete(m.id);
      clearTimeout(t.timer);
      m.error ? t.reject(Error(m.error.message)) : t.resolve(m.result);
    }
  });

  function send(method, params = {}, timeoutMs = 90000) {
    return new Promise((resolve, reject) => {
      const id = ++counter;
      const timer = setTimeout(() => { pending.delete(id); reject(Error('CDP timeout: ' + method)); }, timeoutMs);
      pending.set(id, { resolve, reject, timer });
      ws.send(JSON.stringify({ id, method, params }));
    });
  }

  async function evaluate(expression) {
    const r = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (r.exceptionDetails) throw Error('Eval failed: ' + (r.exceptionDetails.exception?.description || r.exceptionDetails.text));
    return r.result?.value;
  }

  async function until(expression, maxTries = 160, stepMs = 200) {
    for (let n = 0; n < maxTries; n++) {
      try { if (await evaluate(expression)) return; } catch {}
      await pause(stepMs);
    }
    throw Error('Timed out waiting for: ' + expression);
  }

  async function setViewport(width, height) {
    await send('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false });
    await pause(120);
  }

  async function navigate(route) {
    await send('Page.navigate', { url: base + route });
    await until(`location.pathname === ${JSON.stringify(route.split('?')[0])} && document.readyState === 'complete' && !!document.querySelector('main')`);
    await pause(180);
  }

  async function auditLayout(label) {
    const res = await evaluate(`(() => {
      const vis = e => { const r = e.getBoundingClientRect(), s = getComputedStyle(e); return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'; };
      const bodySize = parseFloat(getComputedStyle(document.body).fontSize);
      const overflow = document.documentElement.scrollWidth > innerWidth + 1;
      const controls = Array.from(document.querySelectorAll('button, .btn, input:not([type=hidden]):not([type=checkbox]), select')).filter(vis);
      const smallControls = controls.filter(e => parseFloat(getComputedStyle(e).fontSize) < 15 || e.getBoundingClientRect().height < 42).map(e => e.textContent?.trim().slice(0, 30) || e.tagName);
      const buttons = Array.from(document.querySelectorAll('button, .btn')).filter(vis);
      let overlaps = 0;
      for (let i = 0; i < buttons.length; i++) {
        for (let j = i + 1; j < buttons.length; j++) {
          const a = buttons[i].getBoundingClientRect(), b = buttons[j].getBoundingClientRect();
          if (Math.min(a.right, b.right) - Math.max(a.left, b.left) > 2 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 2) overlaps++;
        }
      }
      return { bodySize, overflow, smallControls, overlaps, width: innerWidth, height: innerHeight };
    })()`);
    check(`Layout audit [${label} ${res.width}x${res.height}]`, res.bodySize >= 16 && !res.overflow && res.smallControls.length === 0 && res.overlaps === 0, JSON.stringify(res));
  }

  async function capture(name, selector = null) {
    if (selector) {
      await evaluate(`document.querySelector(${JSON.stringify(selector)})?.scrollIntoView(); window.scrollBy(0, -90);`);
    } else {
      await evaluate('scrollTo(0, 0)');
    }
    await pause(150);
    const res = await send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
    const bytes = Buffer.from(res.data, 'base64');
    await writeFile(path.join(shots, name), bytes);
    evidence.push({ file: name, sha256: createHash('sha256').update(bytes).digest('hex') });
    console.log('Captured ' + name);
  }

  async function login(subject) {
    await navigate('/dev');
    await evaluate(`(async () => {
      const f = document.querySelector('form[action="/dev/sign-in"]');
      const d = new FormData(f);
      d.set('subject', ${JSON.stringify(subject)});
      const r = await fetch(f.action, { method: 'POST', body: d, credentials: 'same-origin' });
      if (!r.ok) throw Error('login failed');
      return true;
    })()`);
  }

  async function submitForm(formSelector, submitBtnSelector = null, waitSec = 60) {
    const old = await evaluate('performance.timeOrigin');
    await evaluate(`(() => {
      const f = document.querySelector(${JSON.stringify(formSelector)});
      if (!f) throw Error('Missing form: ' + ${JSON.stringify(formSelector)});
      const btn = ${submitBtnSelector ? `document.querySelector(${JSON.stringify(submitBtnSelector)})` : 'null'};
      if (btn) f.requestSubmit(btn); else f.requestSubmit();
    })()`);
    await until(`performance.timeOrigin !== ${old} && document.readyState === 'complete' && !!document.querySelector('main')`, Math.ceil(waitSec * 1000 / 250), 250);
    await pause(200);
  }

  async function setFileInput(selector, filePath) {
    const doc = await send('DOM.getDocument', { depth: -1 });
    const node = await send('DOM.querySelector', { nodeId: doc.root.nodeId, selector });
    if (!node.nodeId) throw Error('File input not found: ' + selector);
    await send('DOM.setFileInputFiles', { nodeId: node.nodeId, files: [filePath] });
  }

  await send('Page.enable');
  await send('Runtime.enable');
  await send('DOM.enable');
  await send('Log.enable');

  // 1. Login & Home Workbench at 1920x1080 and 1366x768
  await setViewport(1920, 1080);
  await login('dev-engineer');
  await navigate('/');
  const homeText = await evaluate('document.body.innerText');
  check('Home shows all 4 core entry cards',
    ['我要開發新程式', '我要提交程式審查', '繼續我的案件', '查看 AI 審查報告'].every(k => homeText.includes(k)) &&
    !homeText.includes('尚未啟用真實 AI 分析')
  );
  await auditLayout('home-1920');
  await capture('01-home-1920.png');

  await setViewport(1366, 768);
  await auditLayout('home-1366');
  await capture('02-home-1366.png');

  // 2. Create New Case (/work/new)
  await setViewport(1366, 860);
  await navigate('/work/new');
  await auditLayout('new-work');
  await evaluate(`(() => {
    document.querySelector('input[name="name"]').value = 'UX重整驗收｜量測資料自動彙整';
    document.querySelector('textarea[name="text"]').value = '測試工程師每天產出多份量測 CSV，需自動檢查欄位格式、彙整成日報並標示異常，並依流程圖區分通過與重測分支。';
  })()`);
  await capture('03-new-work.png');
  await submitForm('form[action="/work-actions/start"]');
  const workUrl = await evaluate('location.pathname');
  check('Created new case and entered Step 1', workUrl.startsWith('/work/') && await evaluate(`document.querySelector('[data-wizard-step="1"]') !== null`), workUrl);

  // 3. Step 1: Upload flowchart (visible directly without expanding details!)
  const uploadVisible = await evaluate(`(() => { const el = document.querySelector('input[name="files"]'); return !!el && el.getBoundingClientRect().height > 0; })()`);
  check('Step 1 flowchart upload box is directly visible', uploadVisible);
  await setFileInput('input[name="files"]', flowchartPath);
  await submitForm('form[action="/work-actions/attachment"]');
  check('Step 1 displays uploaded flowchart file', await evaluate(`document.body.innerText.includes('synthetic-flowchart.png')`));
  await auditLayout('wizard-step1');
  await capture('04-wizard-step1.png');

  // Go to Step 2 via fixed bottom bar CTA
  await submitForm('#step1-revise-form', 'button[name="next"]', 30);
  check('Entered Step 2 (AI read & supplement)', await evaluate(`document.querySelector('[data-wizard-step="2"]') !== null`));

  // Run local read then REAL DGX AI design analysis (qwen3.8:27b)
  await submitForm('form[action="/work-actions/prepare"]:has(input[value="read"])', null, 30);
  await submitForm('form[action="/work-actions/ai-design"]', null, 210);
  const step2Text = await evaluate('document.body.innerText');
  check('Step 2 renders real DGX AI flowchart analysis cleanly',
    step2Text.includes('DGX 本機 AI 分析已連線') &&
    step2Text.includes('DGX AI 需求與流程圖分析結果') &&
    step2Text.includes('qwen3.8:27b')
  );
  await auditLayout('wizard-step2-ai');
  await capture('05-wizard-step2-dgx-ai.png', '#ai-design-report');

  // Test returning to case preserves Step 2 progress & AI output
  await navigate('/');
  await navigate(workUrl);
  check('Returning to case automatically resumes Step 2 with AI output preserved',
    await evaluate(`document.querySelector('[data-wizard-step="2"]') !== null && document.body.innerText.includes('DGX AI 需求與流程圖分析結果')`)
  );

  // Go to Step 3 (AI Design & Module Suggestions)
  await submitForm('#step2-answers-form', 'button[name="viewDraft"]', 30);
  check('Entered Step 3 with AI suggestions and module cards',
    await evaluate(`document.querySelector('[data-wizard-step="3"]') !== null && document.body.innerText.includes('DGX AI 架構、模組與操作簡化建議')`)
  );
  await auditLayout('wizard-step3');
  await capture('06-wizard-step3-design.png');

  // Go to Step 4 (Engineer Confirmation)
  await submitForm('#step3-save-form', 'button[name="wizardTarget"]', 30);
  check('Entered Step 4 (Engineer confirmation)', await evaluate(`document.querySelector('[data-wizard-step="4"]') !== null`));
  await auditLayout('wizard-step4');
  await evaluate(`document.querySelector('#step4-confirm-form input[name="confirmed"]').checked = true;`);
  await submitForm('#step4-confirm-form', 'button[form="step4-confirm-form"]', 30);
  check('Engineer confirmed design and got dev spec download + start dev CTA',
    await evaluate(`document.body.innerText.includes('設計規格已由工程師確認') && !!document.querySelector('form[action="/work-actions/begin-development"]')`)
  );
  await capture('07-wizard-step4-confirmed.png');

  // Begin development -> check /work/submit lists this case!
  await submitForm('form[action="/work-actions/begin-development"]', null, 30);
  await navigate('/work/submit');
  check('/work/submit lists case ready for code upload', await evaluate(`document.body.innerText.includes('UX重整驗收｜量測資料自動彙整')`));
  await auditLayout('submit-code-list');
  await capture('08-submit-code-list.png');

  // Upload vulnerable code ZIP -> Trigger REAL DGX AI Code Review (qwen3-coder:30b)
  await navigate(workUrl + '/code');
  await auditLayout('code-upload');
  await setFileInput('input[name="code"]', vulnZipPath);
  await evaluate(`(() => {
    document.querySelector('textarea[name="instructions"]').value = '執行 MeasurementImporter.cs 匯入量測資料至資料庫。';
    document.querySelector('textarea[name="tests"]').value = '已在本機測試一筆正常 CSV 匯入。';
  })()`);
  await submitForm('#code-submit-form', 'button[form="code-submit-form"]', 45);
  check('Code submission redirects to review report', await evaluate(`document.querySelector('[data-operation-page="report"]') !== null`));

  // Trigger REAL DGX AI Code Review #1 (qwen3-coder:30b)
  await submitForm('form[action="/work-actions/ai-code-review"]', null, 210);
  const reportText = await evaluate('document.body.innerText');
  check('Real DGX AI Code Review renders structured 5-question cards',
    reportText.includes('DGX 本機 AI 程式碼審查已連線') &&
    reportText.includes('DGX AI 程式碼與設計一致性審查報告') &&
    reportText.includes('qwen3-coder:30b') &&
    reportText.includes('為什麼有問題') &&
    reportText.includes('建議怎麼修改') &&
    reportText.includes('修正後要做什麼')
  );
  await auditLayout('ai-code-review');
  await capture('09-ai-code-review.png', '#ai-code-review');

  // Reviewer returns -> Engineer resubmits fixed ZIP -> Reviewer approves -> RD accepts -> Release closes
  await login('dev-reviewer');
  await navigate(workUrl + '/report');
  await evaluate(`document.querySelector('textarea[name="reason"]').value = '依 DGX AI 審查報告，請修正 SQL 注入風險並正確釋放資源後重送。';`);
  await submitForm('form[action="/work-actions/quality"]', 'button[value="return"]', 30);
  check('Reviewer returned code for fix', await evaluate(`document.body.innerText.includes('程式需要修正')`));

  await login('dev-engineer');
  await navigate(workUrl + '/code');
  await setFileInput('input[name="code"]', fixedZipPath);
  await evaluate(`(() => {
    document.querySelector('textarea[name="instructions"]').value = '已全面改用參數化查詢與 using 釋放連線。';
    document.querySelector('textarea[name="tests"]').value = '已重測正常與含特殊字元之輸入，無 SQL 注入風險。';
  })()`);
  await submitForm('#code-submit-form', 'button[form="code-submit-form"]', 45);
  await submitForm('form[action="/work-actions/ai-code-review"]', null, 210);
  check('Resubmitted fixed code completed real DGX AI re-review', await evaluate(`document.body.innerText.includes('DGX AI 程式碼與設計一致性審查報告')`));

  await login('dev-reviewer');
  await navigate(workUrl + '/report');
  await evaluate(`(() => {
    document.querySelector('input[name="conformance"]').checked = true;
    document.querySelector('input[name="security"]').checked = true;
    document.querySelector('input[name="maintenance"]').checked = true;
    document.querySelector('textarea[name="reason"]').value = '已對照設計與 DGX AI 複審報告，確認風險已修正，通過品質覆核。';
  })()`);
  await submitForm('form[action="/work-actions/quality"]', 'button[value="approve"]', 30);

  await login('dev-acceptance');
  await navigate(workUrl + '/acceptance');
  await evaluate(`(() => {
    document.querySelector('textarea[name="scenario"]').value = '於核准 DEV 環境實測匯入與查詢流程。';
    document.querySelector('textarea[name="observations"]').value = '操作順暢，無卡點與重複輸入，異常復原正常。';
    document.querySelector('input[name="operated"]').checked = true;
  })()`);
  await submitForm('form[action="/work-actions/accept"]', 'button[value="accepted"]', 30);

  await login('dev-release');
  await navigate(workUrl + '/closure');
  await evaluate(`(() => {
    document.querySelector('textarea[name="reason"]').value = '已核對開發前設計、DGX AI 與人工品質審查、RD 使用驗收紀錄，同意 DEV 結案。';
    document.querySelector('input[name="confirm"]').checked = true;
  })()`);
  await submitForm('form[action="/work-actions/close"]', null, 30);
  check('Independent human closure succeeded', await evaluate(`document.body.innerText.includes('本案件已完成授權人工結案')`));
  await auditLayout('completed-closure');
  await capture('10-closure-completed.png');

  // Reports Center (/work/reports)
  await navigate('/work/reports');
  check('/work/reports renders cleanly', await evaluate(`document.body.innerText.includes('UX重整驗收｜量測資料自動彙整')`));
  await auditLayout('reports-center');
  await capture('11-reports-center.png');

  check('Zero browser console/CSP errors throughout full E2E', consoleErrors.length === 0, consoleErrors.join(' | '));

  const health = await (await fetch(base + '/health')).json();
  await writeFile(path.join(outDir, 'results.json'), JSON.stringify({
    runtimeSha: health.runtimeSha,
    totalChecks: checks.length,
    passed: checks.length,
    failed: 0,
    consoleErrors,
    screenshots: evidence,
    checks
  }, null, 2));
  console.log(`ALL_REDESIGN_BROWSER_E2E_PASSED: ${checks.length}/${checks.length}`);
  await send('Browser.close').catch(() => {});
} finally {
  if (ws) ws.close();
  if (child.exitCode === null) child.kill();
  await rm(profile, { recursive: true, force: true }).catch(() => {});
}
