# Phase 1 第一批 DEV｜驗收準備與實際驗證

日期2026-12-01（Asia/Taipei）。起始HEAD為0054e33346c1895f86734c76b446242bfaae32aa且工作樹乾淨；已讀最新M0報告（SQL52 PASS／4 E2E BLOCKED）。Owner另行授權DEV實作，不等同M0、D-01～D-06或Production核准。

## 功能與實際路徑

|功能|實作與操作路徑|本次判定|
|---|---|---|
|Blazor與專案管理|`Host/Components`靜態SSR元件、原生表單；`/dev`選測試身分，`/`建立／列出，`/projects/{id}`改名|DEV功能完成；未做正式UI／跨瀏覽器人工驗收|
|只有文字需求也能開始|`DesignDrafts.Start`＋`Gate1Workflow.Start`；專案頁文字需求表單，無Repo前置|DEV PASS|
|附件與版本|`DesignArtifact`／`version_artifact`，專案／案件綁定位置、作者、確認狀態、前版、SHA256；`/design/{project}/{intake}`上傳與下載|DEV PASS；不執行附件、不假裝已做AV／設計內容審查|
|首案模組化流程|明示測試建議＋手動追加／選取責任、介面、變更原因、重用與不拆分理由；Internal及SharedCandidate分開|DEV PASS（流程）；沒有真正AI語意分析或正式共用晉升|
|能力目錄與查詢|`ProjectCatalog`手動登錄Internal能力，勾選已授權範圍查詢，並列版本／契約digest；保存SearchAttempt／Scope／Match|DEV PASS；不是企業Repo索引或全公司無重用能力的證明|
|AI Adapter|`IAiAdvisor`＋`TestDesignAdvisor`，payload保存Schema／來源／工具版／輸入digest與摘要／輸出摘要；畫面與資料明示TestDouble|DEV替身完成；真實AI未接入、未執行推理、未外送需求|
|Gate1人工決策|`Gate1Workflow`協調Design與Governance port；工程師確認版本，reviewer退回／核准，退回新Version／Run，核准Freeze精確基準|DEV PASS；AI及工程師不能自行核准，歷史不可覆寫|
|PostgreSQL持久化|`DevPostgres`受限角色及參數化libpq，001／002、44表／115FK／40RLS／67Trigger|DEV PASS；備份／還原／Host重啟已實測|

`ICurrentActor`隔離已驗證身分來源，`IWorkspaceAuthorization`隔離操作授權，`IApprovalAuthority`隔離目標人工核准；DEV實作由Host在Development環境明確註冊，非DEV啟動先拒絕。Cookie由伺服器簽章、HttpOnly／SameSite Strict／CSRF保護，只信任固定DEV選擇器，不能以JSON humanSubject／claim自行核准。未建立OIDC provider或假稱真實人員驗證成功。

## 已實際執行

|驗證|結果|
|---|---|
|.NET10 Release Build|18專案、SDK10.0.404／runtime10.0.15，0警告／0錯誤|
|既有核心契約|66/66 PASS，原Domain模型未改|
|架構依賴|3/3 PASS，18專案及既有依賴邊不變，仍拒絕循環／未核准套件反例|
|Host Smoke|3/3 PASS：phase1-dev health且政策未核准、沒有舊review／正式放行端點、非DEV環境拒絕啟動|
|新增真實HTTP／DB整合|32/32 PASS：需求、草案、明示AI替身、附件版本、工程師確認、退回重送、錯版／錯誤核准、授權查詢與SQL反向、兩個HTTP交易競爭|
|Host重啟與資料持久化|5/5 PASS：原簽章Cookie仍有效、設計／決策／基準／附件／事件保存、44表／115FK／40RLS／67Trigger與最小權限|
|Migration與資料保護|遷移前DPAPI備份及隔離還原成功；驗證後再次還原44表並對比六類實體筆數；附件加密封裝解密完整性通過|

測試使用合成專案與DEV身分；已核准列是**DEV測試決策**，不是公司批准。附件偽造Project位置測試在檔案存取前被拒；未知／無權查詢不回NoMatches；送審後快照成員追加被DB拒絕；競爭核准一筆成功、一筆409。新測試沒有透過管理員權限執行應用操作來換取通過，管理員只用於隔離fixture／Migration／備份／盤點。

原始輸出位於`artifacts/verification/phase1/`，供審副本位於`docs/reviews/phase1/evidence/`。原M0／.NET9歷史及M0 ZIP保留；沒有把歷史測試結果冒充本次結果。本次未重跑整套52項M0 SQL，而是在新DEV完整套用其防護並執行上述新流程／反向測試；四項真實E2E依然BLOCKED。

## 修正與實測邊界

初期Build的Razor命名／namespace與WebRoot設定錯誤已修正；純SSR不載入互動Blazor JS，設定RequiresAspNetWebAssets=false，沒有為恢復建置打開NuGet來源或新增框架。新增SQL保護曾擋下「案件尚未建立即寫附件」，已改為同交易內先建立案件，不放寬trigger。Host重啟測試曾遇背景子程序繼承PIPE造成等待，已改用DEVNULL並重驗。最終結果以上表及成功JSON為準。

API與SSR／表單已經真實HTTP實測，沒有宣稱完成瀏覽器像素／無障礙／公司RD操作驗收。Native libpq是既有官方Windows工具的本機Adapter，不是正式跨平台／連線池／高負載方案。專案建立會給固定DEV工程師與reviewer會員資格，observer另由受控fixture指派，不能當公司成員管理或RACI實作。

## 未完成與準入判定

|既有M0端到端缺口|狀態|
|---|---|
|真實使用者與跨專案權限／撤銷|BLOCKED：目前只有明示DEV身分與DB會員|
|Gate可信人工權限、issuer、人類／服務身分|BLOCKED：沒有正式身分服務與公司RACI|
|最終人工放行、完整未解問題全集與正式摘要重建|BLOCKED：本批只做Gate1，無最終放行／部署|
|風險撤銷者權限、期限政策與業務再審條件|BLOCKED：不能用DEV Gate1測試宣稱通過|

D-01～D-06全部待人工核准，ADR仍Proposed；正式AI模型／資料處理核准、OIDC、全公司目錄同步、Gate2／3、正式發布、V-00～V-05、離機災難復原與企業政策仍未完成。

**具備第一批DEV功能的有條件驗收準備**：Owner可依README操作驗收；這不是使用者已驗收、公司治理已批准或Production已可上線。下一步只在核定範圍內安排人工功能驗收與正式身分／模型／政策設定，不自動進入正式放行或下一批業務開發。
