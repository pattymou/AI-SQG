# 驗證與重現｜2026-12-01更新

```powershell
./scripts/verify.ps1
./scripts/smoke-test.ps1
```

兩腳本預設使用本專案artifacts/tools/dotnet10/dotnet.exe，亦可傳-DotnetPath與-EvidenceDirectory；SDK pin10.0.404／net10.0。程序級CLI環境在verify結束還原，不修改全域PATH或其他專案SDK。

本次Release Build為18專案、0警告0錯誤，核心console契約66/66、架構檢查3/3、Host Smoke3/3通過。console harness以非零退出表示失敗，不是xUnit，也不把dotnet test空執行當通過。net10 log獨立位於artifacts/verification/net10；net9的8個歷史檔與來源hash另存net9-baseline-56ff7ca。

PostgreSQL已由使用者追加授權安裝本地DEV。整合工具為scripts/postgres_dev.py、scripts/postgres-dev-service.ps1與tests/postgres/verify_dev.py；必須先確認本專用服務、ACL、DPAPI與UAC restart helper，才可重跑隔離庫測試，不能直接用外部連線或現有業務DB。最終23 PASS／0 FAIL／4 GAP，44表、44PK、115FK、74有效Index、41個user trigger，交易／並發／服務重啟驗證均有實際證據。

最新[完整收尾報告](reviews/m0-closeout/verification-results.md)、[PostgreSQL限制](reviews/m0-closeout/postgresql-validation.md)與[net10證據](reviews/m0-closeout/net10-validation.md)取代現況描述；原verification-results.md、Phase0及m0-revision報告保留原日期／SHA／未執行狀態，不能倒改歷史。

未執行：真正OIDC/RBAC、正式AI/provider/受審Repo、V-00～05真實標註AI／RD評測、正式業務流程或Production部署。四項SQL治理GAP及六項政策仍待人處理；本次不宣布M0正式核准。
