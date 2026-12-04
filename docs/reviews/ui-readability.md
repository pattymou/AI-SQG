# 全站UI字體與可讀性改善

2026-12-01；起始HEAD `4ac55e8f1ab273d59a710f7ef77df332a5621d9c`，初始工作樹乾淨。本次只調整兩份CSS及新增必要的瀏覽器驗證程式／紀錄，未改Razor業務邏輯、資料庫、審核規則、權限或其他系統。

## 共用規範

`src/AI.SQG.Host/wwwroot/workbench.css`集中管理字級與文字顏色，基礎`app.css`同步使用共用字級變數，舊進階頁不另保留小字規則。

|用途|共用變數|字級|
|---|---|---|
|頁面主標題|--font-page|30px|
|區塊標題|--font-section|22px|
|卡片及案件名稱|--font-card|20px|
|正文、表單、按鈕、列表、表格|--font-body|16px|
|輔助、版本、狀態、稽核摘要|--font-assist|14px|

基本行高1.65、一般段落1.8，按鈕與單行輸入至少44px；補上placeholder對比、鍵盤focus、可換行狀態標籤及長字串。輔助灰字改為較深的共用色，狀態色保留但提高對比；案件名稱及下一步操作加強字級／字重。桌面主區最大1760px，減少卡片內距與垂直間距，保留簡潔企業風格。小螢幕斷點不會把字體縮回10～13px。

## 實際驗證

`tests/ui/verify_readability.mjs`使用既有Chrome與內建Node CDP，未安裝新套件。於1920×1080、1366×768，各以deviceScaleFactor=1、pageScaleFactor=1（100%縮放）檢查14個情境，共28項檢查／28張截圖：

- 工程師首頁、一般流程看板、新需求、可編輯需求／附件、設計建議、程式提交、問題報告。
- 審核者首頁、結案與歷史、已完成報告、可編輯模組規劃。
- 進階專案表單／能力查詢、管理入口及DEV身分選擇。

所有details在稽核前展開，讓附件、模組、版本及進階表單實際參與字級與布局檢查。驗證逐項量測可見文字至少14px、表單至少16px／44px、主標題28～30px、區塊22px、卡片20px；檢查文字與實際背景合成後的WCAG AA對比（普通文字4.5、大字3）、按鈕不重疊、文件無水平溢出，並保存實際瀏覽器PNG與SHA256。截圖另由工具視覺檢視；這不是所有瀏覽器／OS字型的全面無障礙認證。

測試僅切換明示DEV登入、讀取既有合成案件並在瀏覽器展開details，不提交需求、附件、審核、搜尋或Migration。站內現有確認操作沿用共用表單樣式，沒有新增對話視窗或改變核准流程。未知狀態未靠取消權限或假資料來呈現。

.NET10 Release Build零警告／零錯誤，既有核心66／66、架構3／3及DEV Smoke3／3通過。未把先前32／38項會寫入業務資料的HTTP流程當成本次新跑結果，也未因純樣式變更再造案件。

## 證據及本機DEV

本次測試與截圖集中在`D:\AI-SQG\artifacts\verification\readability`；`results.json`包含每頁實測值、對比／溢出檢查、截圖hash與當時Runtime SHA，`net10`包含Build／核心／架構／Smoke log。檔案留在Git忽略的驗證目錄，避免提交後SHA自我參照。

提交後重新建置並以`scripts/start-dev.ps1 -Background -ExpectedSha (git rev-parse HEAD)`更新本機DEV，再跑瀏覽器驗證，確保`/health.runtimeSha`與最終Commit一致。入口保持 <http://127.0.0.1:5080/dev>。正式AI、OIDC、D-01～D-06與原有BLOCKED事項維持原狀。
