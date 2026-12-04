# 工程師操作流程整合｜驗證紀錄

日期2026-12-01，隔離本機DEV；由Owner授權Phase1前台及必要後端增量。起始HEAD `809d16573c76ca178cf575c18eefbc87f91f7871`，初始工作樹乾淨。D-01～D-06未批准，M0人工決策與四項真實治理E2E仍未因此轉為PASS。

## 實際執行

|項目|實際結果|證據|
|---|---|---|
|.NET10 Release Build|PASS，0 warning／0 error；SDK10.0.404，Runtime10.0.15|evidence/build.log|
|核心契約|66／66 PASS，保留原測試|evidence/core-tests.log|
|架構依賴|3／3 PASS，精確18專案、無新增第三方套件|evidence/architecture-tests.log|
|Host Smoke|3／3 PASS，Development health／舊路由404／Production啟動拒絕|evidence/smoke-tests.log|
|既有HTTP整合|32／32 PASS，含隔離、附件版本、核准重送、偽造身分及並發決策|evidence/http-results.json|
|新增完整流程|38／38 PASS，真實HTTP及PostgreSQL，非mock persistence|evidence/flow-results.json|
|重啟持久化|5／5 PASS，Cookie、核准、附件與稽核歷史；44表／115FK／69Trigger／40RLS及最小權限|evidence/persistence-results.json|
|資料庫Migration與備份|003＋004套用成功，備份及實際隔離還原成功|evidence/migration.json及受控本機備份receipt|
|真實瀏覽器|安裝既有Chrome，原生CDP操作真實表單、檔案輸入及退回；10張PNG|artifacts/verification/workbench/screenshots/manifest.json|

38項新增測試涵蓋：一句需求建立、附件更新及建議新鮮度、需求版本、設計草案／退回／重新核准、凍結文件下載、錯Baseline拒絕、Git僅參照不可核准、純文件ZIP資訊不足、路徑穿越拒絕、未授權讀寫、問題證據與憑證遮蔽、不執行上傳Python、修正新版本與舊Run不能核准、品質退回、RD退回與重新驗收、前置Gate不足阻擋、獨立結案權限、結案鏈保存、歷史報告不可覆寫及重大偏離重開設計與DesignChangeRequest。

自動測試只使用明示合成需求、測試帳號及無害來源封包；包含會建立marker的來源文字只作資料讀取，驗證marker從未產生，沒有執行未知程式。人工驗收紀錄由測試程式合成，不聲稱某個外部DUT已實測通過。瀏覽器證據包含實際建立案件、設計送確認、獨立角色人工確認表單、真實檔案輸入提交及品質退回操作，不是靜態mock畫面。

## 發現與最小修正

既有退回回歸發現003終態檢查函式內`purpose`與資料欄位名稱歧義（PostgreSQL42702），以004前向Migration只更名區域變數，原證據、角色及版本條件保留；32項回歸重跑通過。靜態來源檢查另拒絕把只有README的ZIP當成程式已審查，新增第38項反向驗證。瀏覽器確認版本標籤後修正Razor插值，沒有改業務需求。

## 明確未完成的正式整合

|能力|狀態及限制|
|---|---|
|真實AI設計／品質審查|NOT ENABLED。依需求整理與有限規則不做模型語意推論，所有畫面與報告明示；無公司原始碼上傳外部服務|
|正式OIDC、人員授權及職責分離|BLOCKED。DEV固定角色可手動切換，不是正式人員E2E；非DEV不能啟動|
|四個M0真實治理E2E|仍BLOCKED，不以DEV流程測試宣稱企業E2E已通過|
|Git Repository內容取得|未接入可信授權Reader；保存完整SHA參照但無內容時必為資訊不足|
|完整設計一致性／資安／品質語意|待真實AI及人工審查，現階段須人工取得來源逐項補充；靜態未命中不是全面安全保證|
|自動Build／執行測試／DUT操作|未啟用，不執行上傳程式；工程師紀錄與人工RD情境未由平台執行驗證|
|D-01～D-06、RACI及風險分級|全部待人工核准；DEV保守要求RD及獨立結案，無高風險自動豁免|
|正式發布／部署|未授權、不啟用；DEV結案僅保存鏈結證據|
|災難復原／保存策略|本機加密備份與隔離還原已驗；跨Windows帳號／跨機復原及孤兒檔清理策略待治理|

## 重驗及Runtime追溯

先以`scripts/start-dev.ps1 -Stop`停止有本專案PID憑據且驗證執行檔路徑的Host，再執行Release驗證／Smoke。啟動`-Background -ExpectedSha (git rev-parse HEAD)`必須與實際組件Git版本一致，否則只終止剛建立的自有Host。`/health.runtimeSha`由AssemblyInformationalVersion取得，不從前端文字或可變檔案偽造。

最後提交後重建同一Commit、驗證並更新本機DEV；實際Runtime／binary SHA256在`artifacts/verification/workbench/runtime.json`。截圖manifest記錄當時Runtime SHA及每張圖SHA256。動態Runtime及截圖放Git忽略的受控驗證目錄，避免Commit SHA自我參照；本文件與evidence是同次程式碼的驗證紀錄，不把建置前舊Runtime當成最終Runtime。

具備隔離DEV的工程師流程人工驗收條件；不代表真實AI驗收、公司正式放行、M0政策核准或Production上線。
