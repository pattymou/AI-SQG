# Gate 1 短回答與初稿前進修正

日期2026-12-01；起始HEAD `d737b42af02c73c27a86757de19e478e4139386c`，工作樹乾淨。只修正既有Design準備邏輯、案件操作及必要測試；四模組、18專案、資料庫DDL、權限、核准契約與密碼皆未變更，沒有Migration或Production操作。

## 真正根因

1. `DesignPreparation.Questions`以`answer.Trim().Length < 5`把已保存的短回答重新判為未回答。「部門人員」4字與「不曉得」3字會持續回到相同問題；不是回答沒有保存，而是缺項判斷把它們排除。
2. `Edit("draft")`要求文件已讀取、所有問題答完及人工文件確認完成，與正式設計確認／送審共用高門檻；前台也在條件齊全前隱藏初稿入口，導致無法先用草案釐清未知資訊。
3. 實際瀏覽器另發現案件的`href="#gate1-step-2"`受全站`base href="/"`影響會跳首頁。「返回補充需求」及四步導覽改為含案件路徑的完整站內連結。

## 最小修正與操作差異

|修正前|修正後|
|---|---|
|短於5字持續重問|任何非空回答都保存並退出同一題，不要求加長|
|不知道可能被判未回答，或被長度誤當具體結論|不知道／不曉得／尚未決定／請提供建議等保留原文，顯示為待確認，不冒認既定事實|
|全部問題及文件確認完成才能生成草案|有基本文字需求即可查看初稿；未讀取的文件不納入已分析內容|
|儲存後只繼續問答，沒有初稿出口|明確提供「儲存目前需求」、「查看初步設計草案」及「返回補充需求」|
|查看或重新提交同樣回答可能重建並覆寫草案|資料未變時沿用既有草案與模組選擇，不因反覆查看新增模組或丟失編修|
|初稿與正式送審門檻混在一起|初稿顯示待確認清單；正式確認／送審仍檢查必要資訊、文件、版本及工程師確認，核准仍由獨立人工執行|

既有不可覆寫快照中的短回答會直接被新判斷識別，不需要Owner重答，也沒有批次改寫Owner案件。`PreparationState`僅增加可向後相容的待確認與送審阻擋清單欄位；既有記錄可直接讀取。真實AI尚未啟用，所有草案標示「本機規則整理，未核准」，不聲稱理解流程圖或圖片。

## Owner指定案例

需求「做一個 KM 系統」、使用對象「部門人員」、功能「搜尋、問答、分析都要」、成功與失敗案例「不曉得」：全部原文保存；已答題目不再出現，未知及未提供資訊列為待確認；可直接進入步驟3初稿，但不產生Baseline、不變成AwaitingHuman，也不能繞過正式驗證。

自動化測試只新建合成DEV案件，不改寫Owner實際需求。瀏覽器用同一案例分兩輪保存，另以「不知道」、「尚未決定」、「請提供建議」填入其他未定資訊，確認沒有相同問題反覆出現；實際點擊初稿、返回及重新查看，確認原文及模組ID維持。

## 驗證與證據

- .NET10 Release Build：零警告／錯誤；核心71項、架構5項。
- 新增問答回歸13項：短回答、四種未知回答、不重問、初稿前進、保存續填、重看不覆寫、未讀取不冒認、未授權拒絕及正式送審阻擋。
- 既有Gate1 23項保留；其中「未確認文件不得生成草案」依Owner本次要求改驗證「可生成初稿，但不得確認／正式送審」，新增的反向送審與確認檢查不略過治理防護。
- 既有HTTP32項、完整工作台38項回歸，保留全部安全與核准斷言；DEV Smoke3項。
- 真實Chrome表單操作7項檢查、6張截圖，1366×900、100%縮放；不是靜態mock。

供審文字結果在本目錄`evidence`。完整證據：`D:\AI-SQG\artifacts\verification\qa-progress`；截圖及Runtime SHA／逐圖SHA256在`screenshots\manifest.json`。提交後重新建置並以ExpectedSha核對本機DEV，截圖也更新到同一Runtime版本。

```powershell
# 本專案Host運行時先 ./scripts/start-dev.ps1 -Stop，再Build與Smoke
./scripts/verify.ps1 -EvidenceDirectory artifacts/verification/qa-progress/net10
./scripts/smoke-test.ps1 -EvidenceDirectory artifacts/verification/qa-progress/net10
./scripts/start-dev.ps1 -Background -ExpectedSha (git rev-parse HEAD)
python -X utf8 tests/guided_design/verify_qa_progress.py
python -X utf8 tests/guided_design/verify_flow.py
node tests/guided_design/capture_qa_progress.mjs
```

人工複驗入口：<http://127.0.0.1:5080/dev>，選開發工程師後開啟原案件，可沿用既有回答。正式AI、OIDC及原治理E2E的BLOCKED狀態維持，D-01～D-06仍待人工核准；本次不代表Owner已驗收或公司正式放行。
