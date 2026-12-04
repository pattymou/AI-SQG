# M0 修訂｜剩餘架構風險

日期：2026-11-30。前次AR-01～14與審核結果保留為歷史；下表記錄**修正證據**，不等於自行接受/結案風險。所有優先序為供審建議。

| 原風險 | 本次修正 | 剩餘／人工複審要求 |
|---|---|---|
| AR-01 M0未核准 | 集中D-01～06提案、35WBS與V6檢查 | 六決策、RACI、Repo/AI/測試資料政策、門檻與V6標註集尚未批准；仍阻擋Phase1 |
| AR-02 最終治理缺位 | FinalReleaseDecision/RiskAcceptance與三Gate鏈、時效/補償/再審條件；負向測試 | 真實風險嚴重度、未解Finding全集、再審條件是否觸發、撤銷與授權須由可信持久資料驗證；骨架不能自行接受公司風險 |
| AR-03 模型缺位 | Intake/Artifact/Proposal/Baseline/Conformance/ChangeRequest/Promotion已建 | 新模型、44表DDL正規化與交易順序需人工接受；不得先做Migration |
| AR-04 SDK | 已整理.NET10步驟；保持SDK9不動 | 只有net9測試；LTS SDK、target/pin/smoke調整與重驗仍待環境/程式變更授權 |
| AR-05 僅需求起始 | Intake獨立、Case不強制DesignVersion，首案契約測試 | 真正收件/缺漏引導/工程師確認服務尚無 |
| AR-06 版本/歷史 | Scope/前置收據/RunVersion/PreviousRun、完成lock與唯讀快照；DDL追加式草案 | 不是完整DB不變性；需要交易/併發/來源存在及同專案/前版一致性整合驗證；跨Case重開與撤銷仍需審核 |
| AR-07 身分 | 移除isHuman、可信principal+authority+SoD、Host預設DenyAll | ClaimsPrincipal由真正認證產生、issuer/human/角色/target查證尚未配置；測試fake authority不證明OIDC/RBAC安全 |
| AR-08 能力目錄 | 各Repo範圍/授權/版本/新鮮度/失敗/零命中快照；比較契約 | 真實索引更新worker、可見性投影、來源變更/過期判定、跨案搜尋仍未實作 |
| AR-09 Adapter | 版本化envelope、工具版本/摘要/受控Artifact；typed CommitId | 真實provider、artifact取回/digest驗證、去敏/執行隔離與人工工具證據導入尚無 |
| AR-10 規則證據 | Finding精確RuleVersion、RuleSetVersion、三態確信；非程式證據合法 | 實際規則集合/啟用範圍/版本治理與輸出校準待D-05；DDL FK尚未實測 |
| AR-11 UX | 安全步驟/復原/卡點/證據欄位，Gate1流程產物 | 未有獨立RD、任務前後流程與實際可用性驗收 |
| AR-12 圖文 | ERD/Gate/DDL/架構/ADR同步修訂 | 圖與SQL只靜態核對；未聲稱Mermaid已渲染或PostgreSQL已執行 |
| AR-13 拆分 | 18專案/36參照不變；沒有新層 | Application仍為marker；真正Orchestrator與有用抽象需等核准用例，非本次開發 |
| AR-14 WBS | 原檔不改，獨立提案修正六決策/V6摘要/35列格式；檢出7組提前、28組同週依賴 | 原週數未擅改；FS/SS/部分交付點與20週重估仍待計畫owner核准，來源仍未開始 |

## 安全與證據消費限制

ApprovalReceipt為同程序opaque物件，由Governance建立；非通用API DTO、非簽章，也不能防禦惡意trusted assembly或反射。組合根只能注入經核准的authority，正式服務須從可信資料載入submitter、scope、角色與prerequisite，而非相信client宣稱。Host目前沒有批准端點且全部拒絕，沒有私下啟用核准路徑。

`FinalReleaseDecision.IsEffectiveAt`只檢查本地Scope/時間與風險期限，不是完整授權服務。真正發布程序消費證據前還需確認撤銷、最新政策、所有未解問題、Critical不得跳過與High例外權限、再審條件及原始證據完整性。D-05未核定前不得啟用正式放行。

DDL trigger限制普通應用角色的覆寫，無法阻止DB owner、停用trigger或不受控INSERT；沒有防竄改或可用性保證。物件儲存/證據實際存取/檢查、DB transaction及固定來源完整性皆須未來整合測試。這些限制不是藉口把失敗當通過，也不授權本次進入Phase1。
