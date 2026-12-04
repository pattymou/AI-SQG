# M0收尾｜驗證總表與失敗修正

最新結果見[最後整合審核](final-integration-review.md)：SQL52 PASS／0 FAIL／4 BLOCKED，44表／115FK／56 trigger／40表RLS，.NET10 Build及66／3／3全通過；既有DEV只讀。下表為先前收尾歷史，23 PASS／4 GAP不得當作最新結果。最終M0、D-01～06與ADR仍待人工核准。

日期：2026-12-01（Asia/Taipei）。起始HEAD實查`56ff7cae8cf683faeeafc2d3c18c36ffb8561b6d`，工作樹乾淨。最終Commit及ZIP SHA由交付回覆／manifest提供；技術複審Conditional GO由使用者提供，正式M0仍待人核准。

| 驗證 | 實際結果 |
|---|---|
| .NET10來源／版本 | Microsoft官方metadata與SHA-512通過；SDK10.0.404／runtime10.0.15，專案內host |
| Release Build | 18個net10.0專案，**0警告、0錯誤** |
| 核心契約 | **66/66通過**，既有C#原始碼未改 |
| 架構 | **3/3通過**，18專案／36參照保持不變 |
| Host Smoke | **3/3通過**，使用net10 DLL與所選本機runtime；沒有拿net9結果替代 |
| net9保留 | 舊報告／原ZIP不變；原始8檔另存net9-baseline-56ff7ca及hash，沒有覆寫或重跑冒充 |
| 機器SDK | 之後機器dotnet仍只列9.0.321；未移除／全域安裝／改PATH。PostgreSQL Windows服務是後續獨立追加授權範圍 |
| PostgreSQL來源／服務 | EDB官方指定archive與SHA-256通過；18.7、Running、Automatic、NetworkService、僅127.0.0.1:5432 |
| DEV／角色 | ai_sqg_dev及專用一次性測試庫；ai_sqg_app只有DEV CONNECT，無治理資料／管理權；test role已NOLOGIN |
| DDL／PK／FK／Index | **44表、44PK、115FK、74個有效Index** |
| Trigger／Function | **41個user trigger、3個function**；代表性歷史UPDATE／DELETE拒絕 |
| SQL交易／並發／重啟 | 實際Commit／Rollback、正確完成、兩session競爭與本服務重啟後恢復通過 |
| PostgreSQL整合總結果 | **23 PASS、0 FAIL、4 GAP**；四項治理防護未達成，不是全數通過 |
| 只讀盤點SQL | 已在隔離測試庫執行READ ONLY，非整體安全通過證明 |
| 原始規劃檔 | 相對起始Commit未修改；Word／Excel與原圖保留 |
| 唯讀視覺化 | 完成資料模型與reader／event缺口檢視；無動畫／UI／新表，無真實事件發佈實測 |
| 決策／政策／正式M0 | D-01～06全待核准，簽核欄空白；未開始Phase1 |

## 失敗與修正紀錄

- .NET10第一次Smoke有PowerShell解析錯誤，修正腳本字串替換後Parser及Smoke3/3通過，未壓制Build警告或改核心契約。
- PostgreSQL第一次DDL在保留字authorization處42601中止，交易未形成部分模型；加引號後成功建立44表。
- 下一輪SQL測試21 PASS／2 FAIL／4 GAP，兩項失敗均為generated-column被BEFORE trigger誤比較；修正後全新庫取得23 PASS／0 FAIL／4 GAP。
- 初始化pipe驗證及Windows runtime ACL曾安全失敗，沒有輸出秘密或操作其他服務；修正為驗證受限initdb子程序祖先鏈、區分file／directory ACL並先停本服務管理其runtime ACL。最終服務連線／重啟均通過。
- 測試後SQL只增說明註解／header；summary保留實測版SHA與最終SHA並核對語意未改。DEV的同一保護function已更新註解，沒有變更其他資料庫或核心模型。

## 未解的四項DB治理GAP

直接測試writer可以讀跨Project資料、用錯誤前置Purpose建立Gate3、缺三Gate建立FinalReleaseDecision、保存已過期RiskAcceptance。這些探測均回滾；app無治理寫入權且test role已停用，Host正式authority仍DenyAll。GAP需核定後處理可信寫入／查詢授權／時效／撤銷，不能因FK與trigger存在而宣稱全部已解決。詳[DB報告](postgresql-validation.md)與[未結風險](open-risks.md)。

## 證據位置與重現邊界

| 本機原始證據 | 內容 |
|---|---|
| artifacts/verification/net10 | sdk-info／restore／build／core-tests／architecture-tests／smoke／機器SDK後續清單 |
| artifacts/verification/net9-baseline-56ff7ca | 八檔歷史與原始hash／來源Commit |
| artifacts/verification/postgresql | 各次結果JSON、最終summary，保留失敗，不只留最後成功 |
| artifacts/tools/dotnet10-download.json | Microsoft來源、hash、版本、非全域安裝紀錄 |
| artifacts/tools/postgresql-download.json | EDB來源、hash、版本與最少元件 |

新ZIP只選上述非秘密證據並去識別化本機路徑；不收server runtime log、DB data、DPAPI、password/verifier、SDK／DB binaries或完整Office作者metadata。原始與包內去敏hash分別記錄。提交前檢查Core C#、csproj／正式來源未變、腳本語法、文件連結、staged whitespace；ZIP另驗CRC與逐檔hash。

未執行真實AI API、未知Repo程式、Production Migration、真實V-00～05標註評測／RD驗收或Phase1業務功能。沒有自行批准任何治理決策、ADR、風險接受或正式M0。
