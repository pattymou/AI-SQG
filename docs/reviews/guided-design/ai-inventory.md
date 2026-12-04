# 文字／視覺AI盤點與缺少設定

2026-12-01，依Owner補充授權執行唯讀盤點；沒有付費API申請、外部帳號或公司資料外送。

|範圍|實際盤點|結果及邊界|
|---|---|---|
|本機程序、Windows服務、安裝登錄|Ollama、LM Studio、vLLM、llama、LocalAI、OpenWebUI、AnythingLLM、GPT4All名稱|未找到匹配；不代表公司網路沒有服務|
|已監聽的常見本機埠|11434、1234、8000、8080|未發現；沒有掃描公司網段或嘗試猜測認證|
|目前環境設定名稱|OLLAMA、LMSTUDIO、LLM、AI／MODEL_ENDPOINT、OPENAI、GEMINI、AZURE_AI|未找到模型端點或授權變數；未印出任何憑證|
|AI-SQG受控設定與程式|現有IAiAdvisor、Host組合、模型設定／授權文件|只設定DEV測試替身；未發現公司核准文字／視覺端點、模型ID、憑證位置或資料外送政策|
|內部公司環境|目前沒有提供可讀的模型設定、內網端點或服務目錄入口|無法確認授權及可用能力；未存取CSIT／KM帳密、其他專案設定或瀏覽器個人資料來猜測服務|
|非敏感模型Smoke|只有已核准且可用服務才能執行|**NOT RUN／BLOCKED**：沒有可識別且已核准的端點，不以假成功替代|
|文件解析工具|pdftotext、mutool、tesseract及Python pypdf／fitz／pdfminer／PIL／docx|未找到可用工具／模組；未安裝全域工具。改在現有Adapter加入版本鎖定的本機PdfPig及BCL DOCX解析|
|既有Word安裝|由Word.Application登錄解析LocalServer32，再確認執行檔及FileVersion|找到`C:\Program Files\Microsoft Office\Office16\WINWORD.EXE`，16.0.5569.1000；非root\Office16路徑。未啟動Office或COM處理未知文件，以本機BCL讀正文避免GUI／巨集／授權依賴。Word安裝不代表存在核准文字／視覺AI服務|

現有`AdviceRequest`只有字串prompt，`IAiAdvisor`返回版本化結果與受控證據，但Host目前明示固定測試替身。引導流程不將其結果當作已完成設計分析，不會暗中使用Codex會話或其他外部工具替平台呼叫公司模型。視覺圖片輸入、供應者授權、限流、輸出schema／證據對應與資料政策仍需正式Adapter整合驗證。

## Owner集中補充事項

1. 公司內部模型服務目錄或設定檔位置、服務管理窗口，以及允許唯讀查詢的端點範圍。
2. 供應者／協定、Base URL、文字及視覺模型ID、模型版本、支援格式／大小／上下文限制。
3. 認證方法及本機安全Secret參照位置；若需輸入帳密，應使用安全互動介面，不貼聊天、不寫Git或log。
4. 可傳送的資料類別與授權範圍：需求、文件、圖片、原始碼是否各自允許；資料保存、log、訓練用途與網路／TLS要求。
5. 非敏感Smoke授權、成功標準與後續公司資料使用核准人；真實AI輸出必須提供來源及不確定性，仍不能自動核准設計。

目前只完成可自動執行的本機文件讀取與人工引導。案例D等待上述模型設定與授權後再進行，不自行挑付費外部模型或替公司批准資料外送。
