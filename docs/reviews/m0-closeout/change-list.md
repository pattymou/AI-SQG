# M0收尾｜修改檔案清單

日期：2026-12-01（Asia/Taipei）。起始HEAD實查：`56ff7cae8cf683faeeafc2d3c18c36ffb8561b6d`，工作樹乾淨。

| Path | Change |
|---|---|
| `.gitignore` | Modified |
| `Directory.Build.props` | Modified |
| `README.md` | Modified |
| `database/dev-validation-readonly.sql` | Added |
| `database/schema-draft.sql` | Modified |
| `docs/README.md` | Modified |
| `docs/adr/README.md` | Modified |
| `docs/architecture.md` | Modified |
| `docs/data-model.md` | Modified |
| `docs/reviews/m0-closeout/README.md` | Added |
| `docs/reviews/m0-closeout/change-list.md` | Added |
| `docs/reviews/m0-closeout/governance-decisions.md` | Added |
| `docs/reviews/m0-closeout/net10-validation.md` | Added |
| `docs/reviews/m0-closeout/open-risks.md` | Added |
| `docs/reviews/m0-closeout/postgresql-validation.md` | Added |
| `docs/reviews/m0-closeout/readonly-visualization.md` | Added |
| `docs/reviews/m0-closeout/tool-provenance.json` | Added |
| `docs/reviews/m0-closeout/verification-results.md` | Added |
| `docs/security.md` | Modified |
| `docs/specification-baseline.md` | Modified |
| `docs/verification.md` | Modified |
| `global.json` | Modified |
| `scripts/postgres-dev-service.ps1` | Added |
| `scripts/postgres_dev.py` | Added |
| `scripts/smoke-test.ps1` | Modified |
| `scripts/verify.ps1` | Modified |
| `tests/postgres/verify_dev.py` | Added |


Core C# contracts and the 66-test source, 18 csproj files, ProjectReferences, Solution and original planning files are unchanged.
Changes are limited to project-local SDK/TFM selection, verification/DEV tools, two narrow SQL fixes and review documents.
Windows service, local data, DPAPI profiles, downloaded binaries and raw logs are excluded from Git; only selected sanitized evidence enters the ZIP.
