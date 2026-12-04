# 安全與權限邊界｜M0 修訂

**Phase1 DEV補充**：新增可替換ICurrentActor／IWorkspaceAuthorization，DEV-only組合才使用DevGateAuthority；非DEV仍先拒絕啟動。三個測試身分對應三個受限SQL登入，保留RLS／M0防護；新增目前版本決策與送審快照封存，原ai_sqg_app不擴權。沒有OIDC／真實AI／正式放行；四E2E仍BLOCKED。以下Host僅DenyAll為M0歷史，實際DEV邊界見[Phase1資料保護](reviews/phase1/database-runbook.md)與[驗證](reviews/phase1/verification.md)。

2026-12-01最後補證：可丟棄DEV已實測40表RLS、固定Gate鏈、最終決策結構與風險到期／撤銷，52 PASS／4端到端BLOCKED。應用仍無治理存取權，未啟用正式授權或部署補件到既有DEV。權限與隔離層限制見[最後整合審核](reviews/m0-closeout/final-integration-review.md)；下列真實身分／政策／服務邊界仍有效。

狀態：Proposed。沒有正式認證、授權端點、Repository存取或Production操作；Host只在Development啟動、loopback health，所有Adapter停用。

## 人工批准

`IApprovalAuthority`是未來可信身分/RBAC/目標政策邊界，Host僅註冊DenyAllApprovalAuthority。Approval.Record檢查已認證principal、NameIdentifier、authority授權、提交者不得自審、前置批准/固定Scope；FinalRelease要求與三Gate核准者分離。沒有isHuman布林捷徑。測試使用的FixtureAuthority只是合成測試，絕不能註冊正式Host。

未來authority必須驗證可信issuer/簽章、human vs service、Project membership/角色、真正目標/提交者/未解Finding與來源，以及已核定RACI/風險政策。時間必須來自伺服器UTC時鐘，不接受前端傳入的now作到期判斷。client提供的Principal/Subject/Scope/Receipt都是不可信輸入；正式服務需從可信狀態重建，不能直接交由Domain當成事實。

ApprovalReceipt沒有public constructor，SharedKernel只對Governance.Domain開內部建構權。它是同程序opaque證據，不是簽章/跨程序憑證，不防trusted assembly惡意行為或反射；外部API不得反序列化/信任它。持久化後的批准仍需檢查撤銷、版本、規則與現在的授權政策。

## 專案與工具隔離

Catalog每個搜尋保存授權範圍、每Repo允許/拒絕/未檢查、索引版/新鮮度/時間、失敗與命中。對無權Repo不得回覆私有名稱/原始碼；可見投影及受保護稽核需由後續服務區分。任何無權/失敗/陳舊都不能當全公司無相似能力。

所有工具輸入輸出不可信。Git接收登錄Repository ID與完整CommitId，不接受shell字串；現有實作仍Disabled，不執行外部Repo hooks/build/test/套件安裝。將來需allowlist、來源去敏、資源/網路/憑證限制與核准Runner；Docker本身不足以保證安全。公司未核准前不外送私有資料給AI。

Adapter envelope1.0保存工具/來源/摘要與受控ArtifactLocation；StoreId/ObjectKey禁止絕對URI、相對逃逸及URL編碼混淆。位置不是存取許可，Artifact實際取回仍需權限/內容digest驗證、大小/格式限制與安全呈現。本次未上傳或讀取任何真實證據物件。

## 歷史與放行

DesignVersion/Artifact/Proposal/Baseline、ModulePromotion、Evidence、Approval/Risk/Final採不可變快照。ReviewRun僅允許一次終態完成，並發完成有lock；2026-12-01已實測DEV追加式／Run trigger、交易與SQL並發。DB owner可繞過trigger，append-only也不等於整個快照成員已封存；尚無正式防竄改儲存、可靠工作者或備份，不把局部測試當完整持久授權保證。

Verified Finding可使用非程式碼證據，不要求行號；EvidenceKind與Severity/Certainty分開。受控位置/hash只是可驗證線索，不等於證據已實際驗證。真正檔案/影片/設計文件需完整性與存取稽核。

Gate3通過不自動放行。FinalReleaseDecision局部驗證三Gate同Scope、獨立批准與每項未解風險的有效接受；發布程序消費證據時仍需重驗期限、撤銷、再審條件、Critical/High政策、證據與未解問題全集。平台只有核准證據，沒有部署能力。D-01～06與公司RACI尚待人工批准。
