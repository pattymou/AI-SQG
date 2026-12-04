# M0 修訂｜實際驗證報告

日期：2026-11-30（Asia/Taipei）。起始HEAD實查為`d2422197164f9ddf9a30ea740159ad61fefbbd4d`，起始工作樹乾淨。最終Commit SHA由交付回覆及包內manifest提供，避免文件自我參照。

| 檢查 | 實際結果 | 證據與範圍 |
|---|---|---|
| Restore | 成功 | 既有NuGet.Config清除來源，無新增第三方套件 |
| Release Build | **18專案、0警告、0錯誤** | SDK9.0.321/net9.0；既有verify.ps1 |
| 核心契約測試 | **66/66通過** | 原24項依新規則調整，另新增42項；console harness，不是xUnit |
| 架構測試 | **3/3通過** | 精確依賴圖、非法引用/套件反向案例 |
| 獨立依賴分析 | 18節點、36邊、0循環 | XML解析＋DFS；沒有增刪Project或ProjectReference |
| 本機Host smoke | **3/3通過** | health HTTP200/architectureApproved=false、reviews HTTP404、本機非Development環境名稱啟動預期拒絕；不操作Production |
| DDL靜態核對 | 44表、112組明示FK參照鍵通過 | 只查表/欄位存在及被參照unique鍵，**不是PostgreSQL語法/交易/trigger執行測試** |
| 圖文同步 | 5/5原始圖與Markdown內容相同 | architecture/data-flow/erd/gate-state/gate-flow；未宣稱渲染圖或PDF |
| 原始規劃檔保全 | 9/9未變，Git相對起始HEAD無差異 | 對照Phase0來源SHA；文字接受已記錄的Git LF正規化SHA，Office/PNG原位元未改 |
| WBS提案 | 35唯一工作、6決策、V-00～05、依賴0循環 | 7組開始早於前置完成、28組同週；原週數/完成狀態不變。派生Excel重新開啟，資料條L5:L39與4個保留公式可讀；**未執行Excel重算** |
| .NET10 | **未執行** | SDK/target未改，只有必要升級步驟 |
| PostgreSQL/Migration | **未執行** | 沒有連線、服務變更、SQL執行或Migration |
| 正式V-00～05 | **尚未實測** | 沒有授權標註集/AI/RD驗收；66項合成契約測試不能替代 |

重要測試包括：僅文字Intake與首案Proposal、AI草案不能Freeze、預設DenyAll/未授權/無subject/自審拒絕、Receipt無public constructor、非程式碼七類證據、精確RuleVersion、逐級晉升與專用批准、不同Commit/Baseline拒絕舊批准、Gate2/3前置鏈、過期風險/缺風險/缺Gate/最終角色重疊拒絕、一次完成及8個並發嘗試只完成1次、失敗/無權/過期搜尋非零命中、Adapter版本/來源/受控產物。

最初新增契約版本為62項，隨後補充無subject、並發完成、收據建構與唯讀快照的四項測試及工具manifest綁定後，再執行完整腳本得到最終66項。沒有在程式未變時反覆擴大測試，沒有把未執行項目列成通過。

原始log：`artifacts/verification/restore.log`、`build.log`、`core-tests.log`、`architecture-tests.log`、`smoke-tests.log`。靜態結果：`artifacts/reviews/m0-static-checks.json`。包內只收去敏UTF-8副本，原始/副本SHA分開記錄。

提交前再檢查檔案範圍、文件連結、原始規劃檔、staged whitespace與Git狀態；交付ZIP另檢查CRC、逐檔hash、18個csproj、必要文件與敏感資料。全部工作限AI-SQG，未建立remote、外送原始碼、連接AI/provider/外部Repo、執行未知程式、修改CSIT/KM或部署。
