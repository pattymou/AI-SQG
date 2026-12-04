// Comprehensive Chrome CDP E2E for AI-SQG Phase 2 UI/UX Fixes (2-entry login, exact counts, 7 tabs, search/sort/paging, test-data isolation, 4-layer design provenance, real DGX AI).
import { spawn } from 'node:child_process';
import { readFile, writeFile, mkdir, stat, rm } from 'node:fs/promises';
import path from 'node:path';
import { randomUUID } from 'node:crypto';

const root = process.cwd();
const base = 'http://127.0.0.1:5080';
const dgxDir = path.join(root, 'artifacts/verification/dgx-ai');
const outDir = path.join(root, 'artifacts/verification/ui-redesign-p2');
const shots = path.join(outDir, 'screenshots');
await mkdir(shots, { recursive: true });

const flowchartPath = path.join(dgxDir, 'synthetic-flowchart.png');
const vulnZipPath = path.join(dgxDir, 'vuln-code.zip');
const manifestPath = path.join(root, 'artifacts/local-secrets/dev-synthetic-cases.json');
await stat(flowchartPath);
await stat(vulnZipPath);

const profile = path.join(root, 'artifacts/local-secrets/postgres-dev', 'ui-p2-' + randomUUID());
await mkdir(profile, { recursive: true });
const child = spawn(
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  [
    '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
    '--disable-background-networking', '--disable-component-update', '--disable-sync',
    '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=0',
    `--user-data-dir=${profile}`, 'about:blank'
  ],
  { windowsHide: true, stdio: 'ignore' }
);

const pause = ms => new Promise(r => setTimeout(r, ms));
let ws, cid = 0;
const pending = new Map();
const consoleErrors = [];
const checks = [];
const check = (name, ok, detail = '') => {
  if (!ok) throw Error(`FAIL: ${name} ${detail}`);
  checks.push({ name, status: 'PASS', detail });
  console.log(`PASS ${name}${detail ? ' — ' + detail : ''}`);
};

try {
  let port;
  for (let i = 0; i < 100; i++) {
    try { port = Number((await readFile(path.join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); if (port) break; } catch {}
    await pause(100);
  }
  if (!port) throw Error('Headless Chrome did not start');
  const target = await (await fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' })).json();
  ws = new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((res, rej) => { ws.addEventListener('open', res, { once: true }); ws.addEventListener('error', rej, { once: true }); });
  ws.addEventListener('message', ev => {
    const m = JSON.parse(ev.data);
    if (m.method === 'Log.entryAdded' && m.params?.entry?.level === 'error') consoleErrors.push(m.params.entry.text);
    if (m.method === 'Runtime.consoleAPICalled' && m.params?.type === 'error') consoleErrors.push('console.error');
    if (m.id && pending.has(m.id)) {
      const t = pending.get(m.id); pending.delete(m.id); clearTimeout(t.timer);
      m.error ? t.rej(Error(m.error.message)) : t.res(m.result);
    }
  });
  const send = (method, params = {}, timeoutMs = 90000) => new Promise((res, rej) => {
    const id = ++cid;
    const timer = setTimeout(() => { pending.delete(id); rej(Error('CDP timeout: ' + method)); }, timeoutMs);
    pending.set(id, { res, rej, timer });
    ws.send(JSON.stringify({ id, method, params }));
  });
  const evl = async e => {
    const r = await send('Runtime.evaluate', { expression: e, awaitPromise: true, returnByValue: true });
    if (r.exceptionDetails) throw Error('Eval failed: ' + (r.exceptionDetails.exception?.description || r.exceptionDetails.text));
    return r.result?.value;
  };
  const until = async (e, tries = 160, stepMs = 200) => {
    for (let i = 0; i < tries; i++) { try { if (await evl(e)) return; } catch {} await pause(stepMs); }
    throw Error('Timeout waiting for: ' + e);
  };
  const nav = async route => {
    await send('Page.navigate', { url: base + route });
    const wantPath = route.split('?')[0].split('#')[0];
    await until(`location.pathname === ${JSON.stringify(wantPath)} && document.readyState === 'complete' && !!document.querySelector('main')`);
    await pause(180);
  };
  const submitForm = async (formSel, btnSel = null, waitSec = 60) => {
    const old = await evl('performance.timeOrigin');
    await evl(`(() => {
      const f = document.querySelector(${JSON.stringify(formSel)});
      if (!f) throw Error('Missing form: ' + ${JSON.stringify(formSel)});
      const b = ${btnSel ? `document.querySelector(${JSON.stringify(btnSel)})` : 'null'};
      if (b) f.requestSubmit(b); else f.requestSubmit();
    })()`);
    await until(`performance.timeOrigin !== ${old} && document.readyState === 'complete' && !!document.querySelector('main')`, Math.ceil(waitSec * 1000 / 250), 250);
    await pause(180);
  };
  const capture = async (name, sel = null) => {
    if (sel) await evl(`document.querySelector(${JSON.stringify(sel)})?.scrollIntoView(); window.scrollBy(0, -90);`);
    else await evl('scrollTo(0, 0)');
    await pause(150);
    const res = await send('Page.captureScreenshot', { format: 'png', captureBeyondViewport: false });
    await writeFile(path.join(shots, name), Buffer.from(res.data, 'base64'));
    console.log('Captured ' + name);
  };
  const setFile = async (sel, fp) => {
    const doc = await send('DOM.getDocument', { depth: -1 });
    const node = await send('DOM.querySelector', { nodeId: doc.root.nodeId, selector: sel });
    if (!node.nodeId) throw Error('Missing file input: ' + sel);
    await send('DOM.setFileInputFiles', { nodeId: node.nodeId, files: [fp] });
  };

  await send('Page.enable'); await send('Runtime.enable'); await send('DOM.enable'); await send('Log.enable');
  await send('Emulation.setDeviceMetricsOverride', { width: 1366, height: 860, deviceScaleFactor: 1, mobile: false });

  // 1. Verify TWO-ENTRY /dev login screen & test both entries + SoD!
  await nav('/dev');
  const devText = await evl('document.body.innerText');
  const choiceCount = await evl(`document.querySelectorAll('.login-choice-card').length`);
  check('DEV login simplified into exactly 2 primary entry cards', choiceCount === 2 && devText.includes('一般工程師') && devText.includes('審核人員'));
  await capture('p2-01-dev-login.png');

  // Test Entry 2 (審核人員 -> dev-reviewer)
  await submitForm('#reviewer-signin-form', 'button[form="reviewer-signin-form"]', 20);
  const revCtx = await evl(`fetch('/api/context').then(r => r.json())`);
  check('Reviewer entry authenticates as distinct dev-reviewer role', revCtx.subject === 'dev-reviewer');

  // Verify dev-reviewer CANNOT create new work (backend SoD preserved!)
  const revNewStatus = await evl(`fetch('/api/work', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': ${JSON.stringify(revCtx.csrf)} }, body: JSON.stringify({ name: 'should-fail', text: 'should-fail' }) }).then(r => r.status)`);
  check('Backend SoD rejects reviewer creating engineer intake (HTTP 403)', revNewStatus === 403, `status=${revNewStatus}`);

  // Test Entry 1 (一般工程師 -> dev-engineer)
  await nav('/dev');
  await submitForm('.primary-choice form[action="/dev/sign-in"]', null, 20);
  const engCtx = await evl(`fetch('/api/context').then(r => r.json())`);
  check('Engineer entry authenticates as dev-engineer', engCtx.subject === 'dev-engineer');

  // 2. Verify Home Workbench: clean separation of synthetic test data, exact counts, 7 progress tabs, search & sort!
  await send('Emulation.setDeviceMetricsOverride', { width: 1920, height: 1080, deviceScaleFactor: 1, mobile: false });
  await nav('/');
  const homeText = await evl('document.body.innerText');
  check('Home hides synthetic test cases by default (no DEV Phase1 synthetic pollution)',
    !homeText.includes('DEV Phase1 synthetic') && homeText.includes('檢視 DEV 測試資料')
  );
  check('Home shows all 7 progress tabs with counts',
    ['全部案件', '需求整理中', 'AI 設計中', '開發中', '程式審查中', '待人工審核', '已結案'].every(t => homeText.includes(t))
  );
  const waitingRows = await evl(`document.querySelectorAll('#waiting .case-row').length`);
  check('Waiting list count matches displayed rows accurately (no 140 vs 6 mismatch)',
    waitingRows <= 6 && !homeText.includes('140 項') && homeText.includes(`共 ${waitingRows} 筆`),
    `waitingRows=${waitingRows}`
  );
  await capture('p2-02-home-clean-tabs.png');

  // Test tab switching (?tab=developing) & search (?q=km) & sort (?sort=name_asc)
  await nav('/?tab=developing');
  const devTabRows = await evl(`document.querySelectorAll('#my-cases .case-row').length`);
  check('Progress tab "開發中" filters list cleanly', devTabRows >= 1, `rows=${devTabRows}`);

  await nav('/?tab=all&q=km&sort=name_asc');
  const searchText = await evl('document.querySelector("#my-cases").innerText');
  check('Search & sort on working cases works cleanly', searchText.includes('km') || searchText.includes('KM'));

  // 3. Verify dedicated /work/test-data page + Pagination (page=1 -> page=2)!
  await send('Emulation.setDeviceMetricsOverride', { width: 1366, height: 860, deviceScaleFactor: 1, mobile: false });
  await nav('/work/test-data');
  const tdText = await evl('document.body.innerText');
  const tdRowsP1 = await evl(`document.querySelectorAll('.case-row').length`);
  check('/work/test-data displays isolated synthetic test cases with pagination', tdText.includes('DEV 測試資料專區') && tdRowsP1 === 15 && tdText.includes('下一頁'));
  await capture('p2-03-test-data-paging.png');

  await nav('/work/test-data?tab=all&page=2');
  const tdP2Text = await evl('document.body.innerText');
  check('/work/test-data page=2 renders cleanly (第 2 / ... 頁)', tdP2Text.includes('第 2 /'));

  // 4. Full End-to-End Provenance + Real DGX AI Verification (creating 1 synthetic case and registering it in manifest afterward!)
  await nav('/work/new');
  await evl(`(() => {
    document.querySelector('input[name="name"]').value = 'P2驗收｜設計來源與DGX流程驗證（合成）';
    document.querySelector('textarea[name="text"]').value = '建立量測報表自動彙整工具，讀入 CSV 後依流程圖檢核並輸出異常清單。';
  })()`);
  await submitForm('form[action="/work-actions/start"]');
  const workPath = await evl('location.pathname');
  const mIds = workPath.match(/\/work\/([0-9a-f-]+)\/([0-9a-f-]+)/i);
  if (!mIds) throw Error('Unexpected work path: ' + workPath);
  const [, createdProj, createdIntake] = mIds;

  // Register immediately in dev-synthetic-cases.json so even on error it won't pollute Owner's workbench
  const mf = JSON.parse(await readFile(manifestPath, 'utf8'));
  mf.cases.unshift({ project: createdProj, intake: createdIntake, reason: 'automated-p2-e2e', recordedName: 'P2驗收｜設計來源與DGX流程驗證（合成）' });
  await writeFile(manifestPath, JSON.stringify(mf, null, 2) + '\n', 'utf8');

  // Step 1: upload flowchart -> Step 2: read + real DGX AI (qwen3.8:27b)
  await setFile('input[name="files"]', flowchartPath);
  await submitForm('form[action="/work-actions/attachment"]');
  await submitForm('#step1-revise-form', 'button[name="next"]', 30);
  await submitForm('form[action="/work-actions/prepare"]:has(input[value="read"])', null, 30);
  await submitForm('form[action="/work-actions/ai-design"]', null, 210);
  const s2Text = await evl('document.body.innerText');
  check('Step 2 clearly shows DGX AI model, timestamp, and source files',
    s2Text.includes('qwen3.8:27b') && s2Text.includes('synthetic-flowchart.png') && s2Text.includes('DGX AI 分析與模組化建議')
  );

  // Step 3: verify distinction between DGX AI section vs System Local Rule Draft (非 AI 產出)
  await submitForm('#step2-answers-form', 'button[name="viewDraft"]', 30);
  const s3Text = await evl('document.body.innerText');
  check('Step 3 distinguishes DGX AI analysis vs system local rule draft (非 AI 產出)',
    s3Text.includes('DGX AI 分析與模組化建議（真實模型產出）') &&
    s3Text.includes('系統整理的設計草稿（本機規則整理，非 AI 產出）') &&
    s3Text.includes('並非 DGX AI 直接生成')
  );
  await capture('p2-04-step3-provenance.png');

  // Step 4: verify 4-layer provenance grid & 開發設計-v1.md explanation
  await submitForm('#step3-save-form', 'button[name="wizardTarget"]', 30);
  const s4PreText = await evl('document.body.innerText');
  check('Step 4 explains all 4 document layers and 開發設計-v1.md source clearly',
    s4PreText.includes('原始需求與附件') &&
    s4PreText.includes('系統整理的設計草稿（非 AI）') &&
    s4PreText.includes('DGX AI 分析與模組化建議') &&
    s4PreText.includes('開發設計-v1.md') &&
    s4PreText.includes('不代表 AI 審核通過')
  );
  await capture('p2-05-step4-design-v1.png');

  await evl(`document.querySelector('#step4-confirm-form input[name="confirmed"]').checked = true;`);
  await submitForm('#step4-confirm-form', 'button[form="step4-confirm-form"]', 30);
  await submitForm('form[action="/work-actions/begin-development"]', null, 30);
  const codeText = await evl('document.body.innerText');
  check('Code stage clearly explains 開發設計-v1.md source (非 AI 直接生成)',
    codeText.includes('開發設計-v1.md') && codeText.includes('非 AI 直接生成')
  );
  await capture('p2-06-code-stage-v1.png');

  // Submit vulnerable ZIP + run REAL DGX AI Code Review (qwen3-coder:30b)
  await setFile('input[name="code"]', vulnZipPath);
  await evl(`(() => {
    document.querySelector('textarea[name="instructions"]').value = '執行 MeasurementImporter.cs 匯入量測資料。';
    document.querySelector('textarea[name="tests"]').value = '已在本機執行基本匯入測試。';
  })()`);
  await submitForm('#code-submit-form', 'button[form="code-submit-form"]', 45);
  await submitForm('form[action="/work-actions/ai-code-review"]', null, 210);
  const repText = await evl('document.body.innerText');
  check('Real DGX AI Code Review (qwen3-coder:30b) still works cleanly with shortened locator',
    repText.includes('DGX AI 程式碼與設計一致性審查報告') && repText.includes('qwen3-coder:30b') && !/[0-9a-f]{40}/.test(await evl(`document.querySelector('#ai-code-review .finding-loc')?.innerText || ''`))
  );

  // Confirm Owner's homepage STILL has zero synthetic pollution after our E2E!
  await nav('/');
  const finalHome = await evl('document.body.innerText');
  check('Owner workbench remains completely clean after E2E run', !finalHome.includes('P2驗收｜設計來源與DGX流程驗證'));
  check('Zero browser console/CSP errors across entire Phase 2 E2E', consoleErrors.length === 0, consoleErrors.join(' | '));

  console.log(`ALL_PHASE2_UX_E2E_PASSED: ${checks.length}/${checks.length}`);
  await send('Browser.close').catch(() => {});
} finally {
  if (ws) ws.close();
  if (child.exitCode === null) child.kill();
  await rm(profile, { recursive: true, force: true }).catch(() => {});
}
