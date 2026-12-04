# Phase 1 第一批 DEV 核心功能

Owner已授權2026-12-01開始DEV實作；基準0054e33346c1895f86734c76b446242bfaae32aa，工作樹乾淨。這不是M0／D-01～D-06公司政策核准或正式上線。

保留四模組、18專案與既有Domain。Catalog負責專案／能力／查詢；Design負責文字需求、附件、模組建議與版本；Reviews協調Gate1工作流程；Governance負責人工決策及稽核。Application依賴資料Session port，原Adapters.Disabled專案保留停用工具並新增本機DEV libpq／附件及明示AI替身，避免新增專案；Host只組合Blazor SSR、Cookie測試身分及HTTP操作。不引入NuGet套件或外部框架。

DEV專用固定身分engineer／reviewer／observer，經伺服器簽章Cookie對應獨立DB LOGIN，非DEV啟動一律拒絕。SQL RLS使用session_user，禁止任意客戶端subject/GUC取代登入。會員由受控DB函式建立，不授予應用角色會員管理權。Reviewer不能提交需求，Engineer不能核准；人工確認與Freeze使用現有Domain契約，AI沒有核准權。

新資料庫ai_sqg_phase1_dev，Migration前校驗loopback、cluster、Owner、備份與還原；保留44表及M0全部防護。所有密碼CurrentUser DPAPI；Host不使用管理員密碼。附件放在私有ACL目錄，以安全位置、SHA256、下載授權及大小／副檔名限制保護，不直接渲染或執行附件。

沒有正式模型授權／金鑰：只使用明示DEV測試替身，未實際做AI推理，不外送公司需求。四項M0 E2E BLOCKED持續列入驗收；本次DEV功能測試不等同OIDC、人類權限或公司政策E2E通過。

## 本機啟動與操作

在`D:\AI-SQG`執行（只使用既有專案內SDK與PostgreSQL）：

```powershell
python scripts/phase1-dev.py prepare
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify.ps1 -EvidenceDirectory artifacts/verification/phase1/net10
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-dev.ps1 -Background
```

開啟 `http://127.0.0.1:5080/dev`。選`dev-engineer`→首頁建立專案→輸入文字需求→建立設計案件→上傳附件／產生明示測試建議或手動新增模組→勾選本版模組→確認送審。切換`dev-reviewer`，進入同案件，輸入理由退回或核准。退回後切換engineer追加修訂／附件並重新送審；每次保存獨立DesignVersion與ReviewRun。核准只凍結此DEV設計版本，不是公司政策或正式放行。

專案頁可改名稱、登錄Internal能力，並選擇已授權來源查詢／並列比較版本與契約digest。沒有登錄來源時顯示Incomplete，不是NoMatches；查不到的Repository不被推定沒有相似能力。現階段是手動登錄能力的即時DB查詢，不是全公司原始碼索引或語意搜尋。

附件支援txt、md、mmd、pdf、docx、png、jpg、jpeg、svg，最多5MiB；不執行、不直接渲染，只提供帶副檔名的授權下載。修改附件時明確選取前一版本；系統保留前版，送審時追加工程師確認版本，核准前重新檢查位置與SHA256。模組建議採追加，送審時選取本版內容，未選取的舊建議仍保留。

停止（會驗證PID、執行檔及DLL路徑，不停止其他服務）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-dev.ps1 -Stop
```

## 重現驗證

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-dev.ps1 -Stop
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify.ps1 -EvidenceDirectory artifacts/verification/phase1/net10
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/smoke-test.ps1 -EvidenceDirectory artifacts/verification/phase1/net10
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-dev.ps1 -Background
python -X utf8 tests/phase1/verify_http.py
python -X utf8 tests/phase1/verify_persistence.py
python scripts/phase1-dev.py backup
```

HTTP測試會新增明示合成專案／案件與一個無效附件位置的反向fixture；不刪除或覆寫其他資料，請勿把fixture當真實需求或公司核准。`verify_persistence.py`只重啟本機Host，不重啟PostgreSQL服務。完整驗收／限制見[驗證報告](verification.md)及[Migration與備份](database-runbook.md)。


2026-12-01?????????????????????DEV???????????????[?????](../workbench/README.md)???AI?OIDC????D-01?D-06??????
