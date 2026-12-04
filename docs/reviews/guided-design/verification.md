# Gate1引導式流程｜驗證與人工複驗準備

2026-12-01；隔離`ai_sqg_phase1_dev`與本機loopback Host。未修改DDL、執行Migration、擴大權限或重設密碼。保留原始正式規格文件、四模組、18專案及44表；Owner前次驗收不通過，仍待本次人工複驗，不自行標為已驗收。

## 自動驗證

|項目|結果／範圍|
|---|---|
|.NET10 Release Build|PASS，0 warning／0 error；SDK10.0.404／Runtime10.0.15|
|核心契約|71／71 PASS；原66項保留，新增5項文字讀取、圖片不冒認、損壞PDF、UTF8、Word XXE負向測試|
|架構依賴|5／5 PASS；原3項保留，新增PDF套件錯層及浮動版本拒絕；仍精確18專案|
|既有HTTP回歸|32／32 PASS，保留全部斷言；只在合法送審fixture明確補上新準備前置條件|
|完整工作台回歸|38／38 PASS，保留設計／品質／使用驗收／結案及反向權限；fixture補上新準備，不略過安全驗證|
|新增Gate1 HTTP|23／23 PASS，真實PostgreSQL及HTTP，不是記憶體mock|
|重啟持久化|5項，附件／核准／Cookie／稽核及44表、115FK、69Trigger、40RLS／最小權限|
|DEV Smoke|3項，Development health、舊路由404及Production啟動拒絕|
|實際Chrome操作|真實表單、檔案輸入、保存、返回、編修、確認、提交及獨立人工核准；9張PNG，1366×900／100%縮放|

新增23項涵蓋：文字草案不需架構圖、尚未讀取不得送審、KM動態缺項、進階API不能略過、部分回答續填、附件改版使讀取失效、PDF與DOCX實際內容、無文字／圖像需人工、損壞文件失敗、檔名／版本／digest、未人工確認不得準備、來源化本機草案、設計可編修、工程師確認不等於核准、未授權讀取、自核拒絕、提交才AwaitingHuman、獨立核准建立Baseline、完整設計匯出、需求改變使舊確認失效、退回不能沿用舊確認及歷史文件安全重讀。

修正根因：舊版只用需求文字與替身，沒有附件讀取或前置問題證據；送審只檢查模組數量。新檢查加入正常與進階送審及核准入口。另修正凍結時產生確認副本後，重新讀取誤找當前head而失敗的問題：依本案歷史Artifact ID與digest精確讀取，保留跨案及內容完整性檢查。退回後需新的工程師確認時間，不能重用退回前快照。

## Owner指定情境

|情境|狀態|實際證據|
|---|---|---|
|A 一句簡短需求|PASS（DEV自動操作）|KM文字建立後給少量具體問題，未顯示可送審|
|B 需求書與流程圖|PASS（DEV自動操作）|文字PDF、DOCX、無文字圖形PDF與PNG實際上傳；顯示擷取字串與未辨識部分，人工轉述獨立保存|
|C 不完整需補充什麼|PASS（DEV自動操作）|必要問題、缺項與禁止提前送審，沒有泛用設計冒充分析成果|
|D 真實AI有證據的建議|**BLOCKED**|沒有可確認且已核准的文字／視覺模型；未執行模型Smoke，不假冒PASS|
|E 完成後人工送審|PASS（DEV自動操作）|確認後仍為Draft；另提交才AwaitingHuman，獨立人工核准後才有Baseline|
|F 返回繼續|PASS（DEV自動操作）|部分回答保存後重新導覽，原回答與未完成步驟保留|

全部文件及操作使用自行建立的明示合成資料，不執行上傳來源程式，也不發送文件／圖片至外部AI。這些PASS不能替代Owner使用者驗收、真實AI驗收、OIDC或公司正式治理核准。

## 證據與重驗

供審文字紀錄在本目錄`evidence`。完整Build／核心／架構／Smoke在`D:\AI-SQG\artifacts\verification\guided-design\net10`；新增HTTP結果在`guided-design\http-results.json`；9張截圖與實際操作、案例狀態、Runtime SHA及逐圖SHA256在`guided-design\screenshots\manifest.json`。

```powershell
# 先停止本專案已登記Host，再建置及Smoke
./scripts/verify.ps1 -EvidenceDirectory artifacts/verification/guided-design/net10
./scripts/smoke-test.ps1 -EvidenceDirectory artifacts/verification/guided-design/net10
./scripts/start-dev.ps1 -Background -ExpectedSha (git rev-parse HEAD)
python -X utf8 tests/guided_design/verify_flow.py
python -X utf8 tests/phase1/verify_http.py
python -X utf8 tests/workbench/verify_flow.py
# 持久化依verify_http的合成fixture，重啟Host後執行
python -X utf8 tests/phase1/verify_persistence.py
./tests/guided_design/prepare-browser-fixtures.ps1
node tests/guided_design/capture_ui.mjs
```

提交後重建啟動，確認`/health.runtimeSha`等於Git HEAD，再更新同版本瀏覽器截圖；動態SHA證據留Git忽略目錄，避免自我參照。缺少模型設定集中於[盤點報告](ai-inventory.md)。D-01～D-06未批准，正式OIDC及四個真實治理E2E仍BLOCKED，沒有正式放行或Production部署。
