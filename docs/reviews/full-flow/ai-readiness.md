# 真實AI盤點與整合準備

2026-12-02，僅 AI-SQG 本機 DEV。沒有公司資料外送、付費API申請、外部帳號建立、模型下載或全域工具安裝。

唯讀盤點已重新執行：常見模型服務／程序、安裝登錄、常見本機監聽埠、Process／User／Machine模型環境設定名稱，未找到匹配項。只記錄環境變數名稱，不讀取或輸出憑證值。沒有可識別且可確認授權的AI-SQG模型設定。公司內部服務目錄／核准端點尚未提供，因此**內部環境仍無法確認，不代表公司沒有AI服務**；沒有掃描公司網段、猜測認證或讀取CSIT／KM設定。盤點腳本：scripts/inventory-ai.ps1；結果：artifacts/verification/full-flow/ai-inventory.json。

| 現有能力 | 本次確認／準備 | 實際狀態 |
|---|---|---|
| IAiAdvisor／TestDesignAdvisor | 舊進階DEV替身保留明示標籤，不當成真實模型 | TEST DOUBLE ONLY |
| LocalDocumentReader | 文字PDF、DOCX正文、純文字本機解析；圖片與掃描語意不可冒認 | 文字解析可用；視覺語意BLOCKED |
| ControlledSourceInspector | 受控ZIP靜態初篩、位置／嚴重程度／確定性／修正建議；不執行提交程式 | 非AI，不等於完整資安或設計一致性審查 |
| Catalog | 原有授權查詢、搜尋覆蓋／失敗／零命中保存 | 保留；不能以模型猜測替代實際授權查詢 |
| 新 IAiAnalysis | 設計／程式審查分型、文字與圖片受控參照、文件讀取狀態、版本及來源摘要 | 離線契約準備，不是已接入模型 |
| AiAnalysisOutput | 模型版本、精確輸入摘要、來源引用與定位、嚴重程度與確定性分離；過期或不存在引用拒絕 | 結構驗證，**不證明模型結論語意正確**，不轉成核准 |
| UnavailableAiAnalysis | 明確Disabled，無HTTP client、憑證讀取、偽造成功或產物 | 預設停用 |
| /api/ai/status | 已登入DEV可讀取不可用狀態與缺少設定 | 不回傳秘密或內部端點 |

新契約位於 src/Adapters/Abstractions/AiAnalysis.cs；停用實作位於 src/Adapters/Disabled/UnavailableAiAnalysis.cs。仍為18專案／四模組，沒有新套件、資料表或Migration。InputDigest綁定文件摘要、實際讀取狀態、設計及來源；不允許原始跨專案附件混入，跨案能力必須由原Catalog授權後另存本案查詢快照。模型引用只接受此請求已列入的輸入ID／摘要。Unread／ReadFailed來源不能支持Verified聲明。

沒有供應者協定與授權，因此本次**沒有實作或啟用具網路傳輸的Provider、模型Smoke、AI輸出回寫或真實多模態E2E**。不能僅填一個endpoint或把設定status改成Approved就啟用。config/ai-service.proposed.json只是非啟用檢核表；不被Host讀取為授權，也不可存密碼／API Key。沒有把Codex本身的會話或帳號當成公司平台的授權AI服務。

Owner／公司服務管理者需集中提供：

1. 可唯讀查看的內部服務目錄／核准設定檔位置；服務供應者、內部Base URL、API協定、文字／視覺模型ID與版本，以及支援格式、上下文、大小及逾時限制。
2. 授權依據、核准人、適用DEV／專案範圍與期限；需求、文件、圖片、原始碼、跨案查詢快照各自可傳送的範圍；資料保存／訓練／日誌／TLS規範。
3. 認證方式與受控本機Secret參照位置，及非敏感Smoke授權。不要把API Key或密碼貼聊天或放Git；需要輸入時才開安全介面。

取得上述資訊後，才能對已核准服務實作對應傳輸／輸出解析，先用非敏感文字與合成圖片Smoke，再核對來源引用、設計一致性、提示注入／外送控制、版本及錯誤處理，最後驗證授權資料的AI設計與程式審查。模型輸出始終只是建議，不能自行核准或結案。D-01～D-06及正式OIDC／四項治理E2E仍待處理。

尚待實作的服務整合包括供應者傳輸、模型輸出解析與受控儲存、Finding／RuleVersion證據映射，以及真正AI結果接回案件流程；不是把API Key填入檢核表就已完成。這些需依核准協定、資料與規則範圍實作及驗證，不以單元測試或契約準備計為真實模型PASS。
