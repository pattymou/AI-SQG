# Phase 0｜審核資料包說明

工作區：`D:\AI-SQG`。輸出：`artifacts/reviews/AI-SQG-Phase0-Review.zip`。SHA-256 sidecar：同目錄`AI-SQG-Phase0-Review.zip.sha256`。ZIP是可再生交付物，位於既有Git忽略的artifacts；本地Commit包含文件，不包含ZIP或編譯產物。

## 審查入口

先讀`docs/reviews/phase0/specification-compliance.md`、`architecture-assessment.md`、`architecture-risks.md`與`phase1-readiness.md`。審查建議為**M0 No-Go，等待人工決定**；正式來源內容可讀，但均為尚未核准草案。

受審程式基準：`d37ad81eed217efd6a4080b70aecb335ac3689ad`。本次文件Commit於包內`MANIFEST.json`記錄，不將尚未核准文件稱為已核准基準。

## 收錄白名單

- 現有架構Markdown、ERD、Gate狀態/流程、模組資料流、ADR與可編輯Mermaid；舊「未提供規格」敘述是初始Commit的盤點歷史，最新可讀性以Phase0報告為準。
- Solution、18個csproj與完整結構/直接依賴清單，現有骨架的Domain、Contracts、SharedKernel、Adapter、Host/marker及測試原始碼。這些均為本專案新建治理骨架，為核對依賴和重現Build所需，沒有其他受審公司專案原始碼。
- 現有建置設定、驗證腳本、PostgreSQL DDL**草案**；讀取DDL不代表執行遷移。ZIP供審閱，不自動執行腳本。
- 全部本次審核文件、來源雜湊清單及7份完整UTF-8文字抽取；規劃圖的SVG/PNG與修訂說明。
- 本次restore/build/core/architecture/smoke結果的去敏log副本。最終包內含`REVIEW-README.md`與`MANIFEST.json`，逐檔記錄內容SHA-256、原始SHA-256與去敏標記。

## 排除與去敏

排除`.git/`、`bin/`、`obj/`、本機設定/憑證、環境變數匯出、`.env`、未知檔案、CSIT/KM或其他專案程式與不必要的機器log。

Word/Excel的原始OOXML容器可能附作者/最後編輯者等metadata，因此**原始docx/xlsx只保留在本地Repository，不放進ZIP**；審核包改收完整正文/表格/儲存格/公式與cached值文字快照，並提供原檔SHA供在有權限的本地核對。這不保留Office版面與條件格式，限制已明列。兩張PNG只含IHDR/bKGD/IDAT/IEND，未含文字/EXIF metadata；SVG已解析並檢查無外部引用。

打包時檢查實際秘密值特徵（私鑰、常見存取token、含認證URI、密碼/連線設定賦值）、使用者主目錄、電子郵件與電話等個人資訊特徵，再人工檢閱白名單內容。文件中的`CancellationToken`、權限設計術語或沒有值的風險描述不當作秘密。本地自動化的虛構email在ZIP文件副本中亦移除，原始Repository文件不改。沒有收錄任何真實密碼、token、連線字串或個人敏感資料；此檢查不等同通用DLP產品認證。

## 完整性與重現

1. 從本地文件Commit的追蹤清單選取上述白名單；拒絕路徑逃逸、未知副檔名與未核准原始碼。
2. 建立UTF-8文字副本與必要去敏，逐檔計算雜湊；去敏副本不冒充原檔位元。
3. 寫入ZIP，重新開啟檢查CRC、預期entry清單、18個csproj、四份指定審核報告及每個manifest hash；不執行包內程式。
4. 計算ZIP整包SHA-256並寫sidecar，與包一同交付。ZIP自身不加入自身manifest，避免循環雜湊。

簽核責任、正式文件修訂及任何程式/架構變更皆等待人工審核，不因資料包已建立而自動進入Phase1。
