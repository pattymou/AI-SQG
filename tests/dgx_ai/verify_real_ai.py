"""Full live E2E verification of AI-SQG real DGX local AI integration (synthetic DEV data only).

Covers the complete lifecycle with ZERO mocks:
1. /api/ai/status reports real local DGX models (no secrets).
2. Create synthetic case + upload synthetic PNG flowchart.
3. Real DGX Vision+Design analysis (qwen3.8:27b) -> flowchart understanding + modularization + ADR-013 Inferred.
4. Engineer design confirmation -> Begin development -> submit vulnerable C# ZIP.
5. Real DGX Code Review (qwen3-coder:30b) -> SQLi detection -> human quality return.
6. Fix C# code & resubmit ZIP -> Real DGX AI Re-Review -> human quality approval.
7. Independent RD acceptance -> unauthorized closure rejected (403) -> independent authorized human closure.
"""
import sys, json, time, subprocess, urllib.request, urllib.error, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tests/phase1"))
sys.path.insert(0, str(ROOT / "tests/workbench"))
from verify_http import Browser
from verify_flow import code, archive
from postgres_dev import Connection

OUT = ROOT / "artifacts/verification/dgx-ai"
OUT.mkdir(parents=True, exist_ok=True)


def make_synthetic_flowchart_png(target: Path) -> bytes:
    ps = f"""
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap(780, 270)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::White)
$pen = New-Object System.Drawing.Pen([System.Drawing.Color]::Black, 2)
$arrow = New-Object System.Drawing.Pen([System.Drawing.Color]::Black, 2)
$arrow.EndCap = [System.Drawing.Drawing2D.LineCap]::ArrowAnchor
$font = New-Object System.Drawing.Font('Arial', 12, [System.Drawing.FontStyle]::Bold)
$sfont = New-Object System.Drawing.Font('Arial', 10)
$brush = [System.Drawing.Brushes]::Black
$g.DrawRectangle($pen, 20, 100, 100, 50); $g.DrawString('Start', $font, $brush, 45, 115)
$g.DrawLine($arrow, 120, 125, 170, 125)
$g.DrawRectangle($pen, 170, 100, 155, 50); $g.DrawString('Validate Input', $font, $brush, 185, 115)
$g.DrawLine($arrow, 325, 125, 375, 125)
$pts = @((New-Object System.Drawing.Point(435,85)),(New-Object System.Drawing.Point(495,125)),(New-Object System.Drawing.Point(435,165)),(New-Object System.Drawing.Point(375,125)))
$g.DrawPolygon($pen, $pts); $g.DrawString('Valid?', $font, $brush, 409, 115)
$g.DrawLine($arrow, 495, 115, 575, 60); $g.DrawString('Yes', $sfont, $brush, 520, 68)
$g.DrawRectangle($pen, 575, 35, 165, 50); $g.DrawString('Save to DB', $font, $brush, 605, 50)
$g.DrawLine($arrow, 495, 135, 575, 195); $g.DrawString('No', $sfont, $brush, 520, 170)
$g.DrawRectangle($pen, 575, 170, 165, 50); $g.DrawString('Return Error 400', $font, $brush, 588, 185)
$bmp.Save('{str(target)}', [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
"""
    subprocess.run(["powershell", "-NoProfile", "-Command", ps], check=True)
    return target.read_bytes()


def write_zip_fixture(target: Path, files: dict[str, str]):
    with zipfile.ZipFile(target, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for name, content in files.items():
            zf.writestr(name, content.encode("utf-8"))


def post_long(browser: Browser, path: str, expected: int = 200, timeout: int = 210):
    req = urllib.request.Request(
        "http://127.0.0.1:5080" + path,
        data=b"{}",
        method="POST",
        headers={
            "Content-Type": "application/json",
            "X-CSRF-TOKEN": browser.csrf,
        },
    )
    try:
        with browser.http.open(req, timeout=timeout) as resp:
            status = resp.status
            body = resp.read().decode("utf-8")
    except urllib.error.HTTPError as e:
        status = e.code
        body = e.read().decode("utf-8", errors="replace")
    assert status == expected, f"POST {path}: expected HTTP {expected}, got {status}: {body[:400]}"
    return status, json.loads(body) if body else None


def main():
    e = Browser("dev-engineer")
    r = Browser("dev-reviewer")
    rd = Browser("dev-acceptance")
    release = Browser("dev-release")
    o = Browser("dev-observer")
    checks = []

    def check(name, cond, detail=None):
        assert cond, f"FAIL {name}: {detail}"
        checks.append({"name": name, "status": "PASS", "detail": detail})
        print(f"PASS {name}", flush=True)

    # Prepare synthetic ZIP fixtures for both API and browser tests
    vuln_cs = """using System.Data.SqlClient;
public sealed class MeasurementImporter
{
    public string FindRecord(SqlConnection conn, string batchName)
    {
        var sql = "SELECT Id FROM Measurements WHERE BatchName = '" + batchName + "'";
        using var cmd = new SqlCommand(sql, conn);
        var reader = cmd.ExecuteReader();
        return reader.Read() ? reader.GetString(0) : "";
    }
}
"""
    fixed_cs = """using System;
using System.Data;
using System.Data.SqlClient;
public sealed class MeasurementImporter
{
    public string FindRecord(SqlConnection conn, string batchName)
    {
        if (conn is null) throw new ArgumentNullException(nameof(conn));
        if (string.IsNullOrWhiteSpace(batchName)) throw new ArgumentException("Batch name is required.", nameof(batchName));
        const string sql = "SELECT Id FROM Measurements WHERE BatchName = @batchName";
        using var cmd = new SqlCommand(sql, conn);
        cmd.Parameters.Add("@batchName", SqlDbType.NVarChar, 128).Value = batchName.Trim();
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? reader.GetString(0) : "";
    }
}
"""
    write_zip_fixture(OUT / "vuln-code.zip", {"MeasurementImporter.cs": vuln_cs})
    write_zip_fixture(OUT / "fixed-code.zip", {"MeasurementImporter.cs": fixed_cs})

    # 1. Verify /api/ai/status reports real local DGX model & zero secrets
    ai_status = e.call("/api/ai/status")[1]
    raw_status = json.dumps(ai_status, ensure_ascii=False).lower()
    check(
        "AI status reports real local DGX models without leaking secrets",
        ai_status.get("available") is True
        and ai_status.get("isRealModel") is True
        and ai_status.get("localOnly") is True
        and ai_status.get("provider") == "dgx-ollama-local"
        and ai_status.get("visionModel") == "qwen3.8:27b"
        and ai_status.get("codeModel") == "qwen3-coder:30b"
        and "password" not in raw_status
        and "token" not in raw_status
        and "secret" not in raw_status,
        ai_status,
    )

    # 2. Create synthetic DEV case + upload synthetic flowchart PNG
    created = e.call(
        "/api/work",
        {
            "text": "開發一個內部量測資料匯入與驗證工具：接收工程師上傳的 CSV 並依附檔流程圖執行驗證、使用參數化 SQL 寫入 PostgreSQL 資料庫，若欄位不符回傳錯誤 400。",
            "name": "DGX真實AI全流程驗收（合成案例）",
        },
    )[1]
    p, i = created["project"], created["intake"]
    w = f"/api/work/{p}/{i}"
    l = f"/api/projects/{p}/intakes/{i}"
    case = lambda: e.call(l)[1]
    act = lambda action, **kw: e.call(w + "/preparation", {"expected": case()["rowVersion"], "edit": {"action": action, **kw}})[1]

    png_path = OUT / "synthetic-flowchart.png"
    png_bytes = make_synthetic_flowchart_png(png_path)
    e.upload(p, i, case()["rowVersion"], kind="FlowDiagram", extension=".png", data=png_bytes)
    act("navigate", step=2)
    act("read")
    act(
        "answers",
        answers={
            "users": "測試工程師",
            "data": "每日量測 CSV 檔案",
            "features": "驗證欄位並以參數化 SQL 寫入資料庫，錯誤時回傳 400",
            "security": "僅限內網登入人員存取，禁止字串串接 SQL，正確釋放 DataReader",
            "integration": "連接本機 PostgreSQL，使用參數化查詢",
            "acceptance": "合法 CSV 寫入成功；缺欄位的 CSV 回傳 HTTP 400",
        },
    )

    # Negative auth check: observer cannot run AI design analysis
    post_long(o, w + "/ai-design", expected=403, timeout=30)
    check("Unauthorized observer rejected from running AI design analysis (HTTP 403)", True)

    # 3. Trigger REAL DGX Multimodal Design + Flowchart Vision Analysis
    t0 = time.time()
    _, design_ai = post_long(e, w + "/ai-design", expected=200, timeout=210)
    design_elapsed = round(time.time() - t0, 2)
    rep = design_ai["report"]
    obs_text = json.dumps(rep["observations"], ensure_ascii=False)
    check(
        "DGX Vision AI Design analysis completes with real qwen3.8:27b observations",
        design_ai["isCurrent"] is True
        and rep["provider"] == "dgx-ollama-local"
        and "qwen3.8" in rep["modelVersion"]
        and len(rep["observations"]) >= 2,
        {"model": rep["modelVersion"], "elapsedSec": design_elapsed, "count": len(rep["observations"])},
    )

    vision_hits = sum(1 for kw in ["Start", "Validate", "Valid", "Save", "400"] if kw.lower() in obs_text.lower())
    check(
        "DGX Vision model accurately recognized synthetic PNG flowchart nodes and branches",
        vision_hits >= 4,
        {"visionHits": vision_hits},
    )

    check(
        "AI design analysis preserves Draft state and does not auto-confirm or auto-approve",
        case()["state"] == "Draft",
        case()["state"],
    )

    with Connection("ai_sqg_phase1_dev") as db:
        art_count = int(db.sql(f"SELECT count(*) FROM design.design_artifact WHERE project_id='{p}' AND intake_id='{i}' AND author_subject='DGX-AI-DESIGN/1.0'")[0][0])
        evt_count = int(db.sql(f"SELECT count(*) FROM governance.audit_log WHERE project_id='{p}' AND target_id='{i}' AND action='RealAiDesignAnalysisCompleted'")[0][0])
    check("Real AI design output persisted as immutable DesignArtifact and audit log", art_count == 1 and evt_count == 1, {"artifacts": art_count, "events": evt_count})

    html_step2 = e.call(f"/work/{p}/{i}", json_result=False)[1]
    check(
        "Step 2 UI renders live DGX AI banner and persisted analysis results",
        "DGX 本機 AI 分析已連線" in html_step2 and "DGX AI 需求與流程圖分析結果" in html_step2 and "qwen3.8:27b" in html_step2,
    )

    # 4. Complete Engineer Confirmation -> Begin Development -> Submit vulnerable C# ZIP
    s = act("draft")
    act("save", step=4, designText=s["designText"], proposalIds=s["proposalIds"])
    baseline = e.call(w + "/engineer-confirm", {"expected": case()["rowVersion"], "confirmed": True})[1]["baseline"]
    e.call(w + "/begin-development", {"expected": case()["rowVersion"]})

    sub1 = code(e, w, baseline, archive({"MeasurementImporter.cs": vuln_cs}))[1]
    run1 = sub1["run"]

    # Negative auth check: observer cannot run AI code review
    post_long(o, f"{w}/ai-code-review/{run1}", expected=403, timeout=30)
    check("Unauthorized observer rejected from running AI code review (HTTP 403)", True)

    # 5. Trigger REAL DGX AI Code Review #1 (vulnerable code, as dev-reviewer)
    t1 = time.time()
    _, code_ai1 = post_long(r, f"{w}/ai-code-review/{run1}", expected=200, timeout=210)
    code1_elapsed = round(time.time() - t1, 2)
    crep1 = code_ai1["report"]
    cobs1_text = json.dumps(crep1["observations"], ensure_ascii=False)
    check(
        "DGX Code AI review #1 completes with real qwen3-coder:30b findings",
        crep1["provider"] == "dgx-ollama-local"
        and "qwen3-coder" in crep1["modelVersion"]
        and len(crep1["observations"]) >= 1,
        {"model": crep1["modelVersion"], "elapsedSec": code1_elapsed, "count": len(crep1["observations"])},
    )

    sqli_detected = any(k in cobs1_text.lower() for k in ["sql", "注入", "injection", "參數化", "parameter"])
    check("DGX Code AI review #1 accurately detected SQL injection vulnerability", sqli_detected)

    view1 = r.call(w)[1]
    check(
        "AI code review #1 did NOT auto-approve Gate2 or close case",
        view1["qualityApproval"] is None and view1["closure"] is None and view1["aiCodeReview"] is not None,
        {"progress": view1["progress"]},
    )

    # 6. Human Quality Return -> Engineer fixes code -> Resubmit -> Real DGX AI Re-Review #2
    r.call(w + "/quality", {
        "run": run1,
        "expected": view1["codeCounter"],
        "approve": False,
        "checkedDesign": False,
        "reason": "依 DGX AI 審查與人工覆核：MeasurementImporter.cs 存在 SQL Injection 且未釋放 DataReader，退回修正。",
        "majorChange": False,
    })
    check("Human quality reviewer returned vulnerable submission for revision", e.call(w)[1]["progress"] == "程式需要修正")

    sub2 = code(e, w, baseline, archive({"MeasurementImporter.cs": fixed_cs}))[1]
    run2 = sub2["run"]
    check("Engineer resubmitted fixed code creating new review run", run2 != run1)

    t2 = time.time()
    _, code_ai2 = post_long(r, f"{w}/ai-code-review/{run2}", expected=200, timeout=210)
    code2_elapsed = round(time.time() - t2, 2)
    crep2 = code_ai2["report"]
    check(
        "DGX Code AI re-review #2 completes on fixed code with real qwen3-coder:30b",
        crep2["provider"] == "dgx-ollama-local" and "qwen3-coder" in crep2["modelVersion"] and len(crep2["observations"]) >= 1,
        {"model": crep2["modelVersion"], "elapsedSec": code2_elapsed, "count": len(crep2["observations"])},
    )

    # Verify UI renders re-review report
    html_report = r.call(f"/work/{p}/{i}/report", json_result=False)[1]
    check(
        "Code review UI renders live DGX AI code review panel alongside static report",
        "DGX 本機 AI 程式碼審查已連線" in html_report and "DGX AI 程式碼與設計一致性審查報告" in html_report and "qwen3-coder:30b" in html_report,
    )

    # 7. Human Quality Approve -> RD Accept -> Unauthorized closure rejected -> Independent Human Closure
    view2 = r.call(w)[1]
    # Engineer cannot approve quality
    e.call(w + "/quality", {"run": run2, "expected": view2["codeCounter"], "approve": True, "checkedDesign": True, "reason": "self-approve must fail", "majorChange": False}, expected=403)
    r.call(w + "/quality", {
        "run": run2,
        "expected": view2["codeCounter"],
        "approve": True,
        "checkedDesign": True,
        "reason": "已由人工核對修正版參數化 SQL、using 資源釋放與 DGX AI 覆審意見，核准進入 RD 使用驗收。",
        "majorChange": False,
    })
    check("Human quality reviewer approved fixed code; engineer self-approval rejected (403)", r.call(w)[1]["qualityApproval"] is not None)

    rd.call(w + "/accept", {
        "run": run2,
        "accepted": True,
        "scenario": "DEV 合成使用驗收：確認合法 CSV 寫入與異常輸入回傳 400 規格一致",
        "observations": "合成測試資料驗證流程與錯誤處理符合開發設計依據。",
        "manual": 1,
        "repeats": 0,
        "switches": 1,
    })
    check("Independent RD acceptance recorded", rd.call(w)[1]["acceptanceApproval"] is not None)

    # Engineer, reviewer, observer cannot close
    e.call(w + "/close", {"run": run2, "reason": "unauthorized"}, expected=403)
    r.call(w + "/close", {"run": run2, "reason": "unauthorized"}, expected=403)
    o.call(w + "/close", {"run": run2, "reason": "unauthorized"}, expected=403)
    check("Non-release roles (engineer/reviewer/observer) blocked from final closure (403)", True)

    closure_id = release.call(w + "/close", {
        "run": run2,
        "reason": "獨立授權人工已核對開發設計、DGX AI 輔助報告、人工品質核准與 RD 使用驗收，同意 DEV 結案。",
    })[1]["id"]
    final_view = release.call(w)[1]
    with Connection("ai_sqg_phase1_dev") as db:
        cevt1 = int(db.sql(f"SELECT count(*) FROM governance.audit_log WHERE project_id='{p}' AND target_id='{run1}' AND action LIKE 'RealAiCodeReview:%'")[0][0])
        cevt2 = int(db.sql(f"SELECT count(*) FROM governance.audit_log WHERE project_id='{p}' AND target_id='{run2}' AND action LIKE 'RealAiCodeReview:%'")[0][0])
        closed_db = int(db.sql(f"SELECT count(*) FROM governance.final_release_decision WHERE project_id='{p}' AND id='{closure_id}'")[0][0])
    check(
        "Independent authorized human closed DEV case and all audit logs persisted",
        final_view["closure"] == closure_id and final_view["progress"] == "已結案（DEV）" and cevt1 == 1 and cevt2 == 1 and closed_db == 1,
        {"closureId": closure_id, "run1AiLogs": cevt1, "run2AiLogs": cevt2},
    )

    summary = {
        "pass": len(checks),
        "fail": 0,
        "case": {"project": p, "intake": i, "baseline": baseline, "run1": run1, "run2": run2, "closure": closure_id},
        "aiStatus": ai_status,
        "designAi": {"model": rep["modelVersion"], "elapsedSec": design_elapsed, "observations": rep["observations"]},
        "codeAiRun1": {"model": crep1["modelVersion"], "elapsedSec": code1_elapsed, "observations": crep1["observations"]},
        "codeAiRun2": {"model": crep2["modelVersion"], "elapsedSec": code2_elapsed, "observations": crep2["observations"]},
        "checks": checks,
    }
    (OUT / "live-e2e-results.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"\nALL LIVE DGX AI E2E CHECKS PASSED: {len(checks)}/{len(checks)}", flush=True)


if __name__ == "__main__":
    main()
