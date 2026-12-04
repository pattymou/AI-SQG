# 工程師工作台｜DEV操作與人工驗收

日期2026-12-01；起始HEAD `809d16573c76ca178cf575c18eefbc87f91f7871`，工作樹乾淨。保留四模組、18專案、原Domain模型、44表及既有核准鏈。本次增加實際前台與後端流程，沒有正式AI、OIDC或公司治理核准。

## 操作入口

開啟 <http://127.0.0.1:5080/dev>，選擇明示DEV角色。首頁 <http://127.0.0.1:5080/> 有「我要開發新程式」、「我的開發案件」、「等待我處理的事項」、「已完成的審核報告」與三欄看板。`/advanced`保留原專案／設計／能力目錄進階操作，一般工程師不必先設定Registry或理解Gate。

1. 開發工程師於`/work/new`填寫需求文字；案件名稱選填。一次交易建立專案、需求、案件、需求附件與稽核事件，直接進入`/work/{project}/{intake}`。
2. 可補充需求說明、流程圖、架構圖、UI或技術文件，每份最多5MiB。附件與需求皆保留版本，不用架構圖也可開始；多附件逐份保存，不宣稱整批原子性。
3. 「整理需求與設計建議」根據實際文字摘錄、附件摘要及可見授權能力目錄整理七個議題，包括流程、分工、不拆分理由、外部風險與重用限制。這是本機前置整理及明示AI測試替身，不是模型推理；未解析PDF、Word或圖片語意。修改輸入後必須重新整理才可正常送確認。進階頁可修訂具體模組草案。
4. 核對後送人工確認。切換「設計／品質審核者」，可退回或核准本次精確版本，工程師不能自核。核准後顯示「開發中」，可下載凍結Markdown設計文件，下一步為完成開發後提交程式碼。平台不會自行將內容傳給Codex、Gemini或外部AI。
5. 同一案件提交程式ZIP（最多20MiB），或HTTPS Git URL與完整40／64位Commit，附執行說明及工程師測試紀錄。ZIP只在記憶體靜態讀取，不解壓到執行目錄、不建置、不還原套件、不執行。Git Reader未接入，只有參照時明示資訊不足，不能假裝已讀Commit。ZIP來源版本採實際內容SHA256，宣告Git SHA另存且未驗證。
6. 報告區分通過建議、建議改善、必須修正、資訊不足。問題有檔案／行號、風險程度、證據確定性、RuleVersion與改善建議；憑證值不印在報告。現行僅明文憑證、動態執行線索、完整重複內容規則，不能取代完整架構／資安語意審查。審核者須人工取得來源核對設計、品質、資安與維護性，或退回修正；重大偏離返回設計重審並追加DesignChangeRequest。
7. 修正後重送建立新的Revision／ReviewRun及前次關聯，舊報告保留。過期Run、不同Baseline及已結案版本不能沿用舊核准或靜默覆寫。
8. 品質確認後，「RD使用驗收者」記錄實際情境、結果、人工／重複輸入／切換次數與必要安全復原檢查；可退回工程師。平台未連接DUT，不會執行提交程式；自動測試中的RD紀錄均為明示合成資料，不代表真實程式已驗收。
9. 「結案授權者」核對同設計、同來源的三階段人工證據及無阻擋項才能結案。工程師、品質審核者、AI不能代為結案。DEV結案不是公司正式發布核准，不觸發Production部署。

## 分工及資料保護

|DEV角色|用途|禁止事項|
|---|---|---|
|dev-engineer|需求、附件、工作草案、程式及重送|不能新增人工Approval／Baseline或結案|
|dev-reviewer|設計／品質確認、退回及重大偏離判定|不能代為RD通過或最終放行|
|dev-acceptance|RD情境與使用驗收|不能核准設計／品質或結案|
|dev-release|獨立檢查三階段證據及DEV結案|不能代為工程師或前階段審核者|
|dev-observer|只看已授權資料|不能猜Project ID讀其他專案或改資料|

五角色各有獨立DB登入，均無Superuser／Createdb／Createrole／Replication／BypassRLS／Inherit。原有三個密碼及Owner管理員密碼未重設；新增兩個DEV登入只以CurrentUser DPAPI保存。固定測試身分可以在本機切換，不是正式人員職責分離保證；非Development拒絕啟動。正式OIDC及企業授權驗收仍BLOCKED。

新專案由受控DEV建立函式固定加入工程師、審核、使用驗收、結案角色，觀察者不會自動取得權限。正式人員指派、企業角色矩陣及風險分級策略待公司決策，不能用這五個固定身分正式營運。

## 資料庫及架構

`scripts/workbench-dev.py`只接受既有隔離`ai_sqg_phase1_dev`，先備份並實際還原到新受限驗證庫才套用`workbench-dev-003.sql`與`004.sql`。003增加角色／前台狀態守衛及四個DEV規則版本；004只修正終態證據函式的變數名稱歧義，沒有取消安全檢查。兩者以函式註解SHA256校驗，不符拒絕覆寫。仍44表、115FK、40張RLS表，Trigger由67增至69；無新增資料表、專案或套件。

Host不讀管理員密碼。應用以專用登入及真正session_user套用RLS；套用前後備份採DPAPI並實際隔離還原，附件另有加密封裝逐檔hash驗證。跨機／離機災難復原未驗證，換Windows帳號或重灌不能只複製DPAPI檔。

`DevelopmentWorkbench`串接Catalog建立、Design版本／建議、Reviews來源／報告／重送、Governance可信ApprovalReceipt。`IProjectProvisioner`、`IWorkflowDecisions`、`IControlledSourceInspector`沿原依賴方向加入現有專案，無跨模組Domain直接依賴。版本化JSON結果存在私有ArtifactStore，由不可覆寫ReviewRun.result_digest綁定；下載核對Project、Run及SHA。檔案與DB交易不是分散式原子提交，失敗可能留不可見孤兒檔；未新增自動刪檔工具，保留策略待治理。

[可編輯流程圖](workflow.mmd)；[驗證與限制](verification.md)。10張實際瀏覽器操作截圖與manifest：`D:\AI-SQG\artifacts\verification\workbench\screenshots`，涵蓋首頁、看板、需求建立、建議、人工確認、程式提交、靜態報告、人工退回、阻擋證據及DEV結案。
