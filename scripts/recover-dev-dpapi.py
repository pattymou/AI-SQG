"""AI-SQG local DEV DPAPI preflight & controlled recovery tool.

Strict safety guarantees:
- Restricted exclusively to local loopback 127.0.0.1:5432 and data_directory D:/AI-SQG/artifacts/postgres-dev/data.
- Never reads passwords from CLI args, environment variables, or chat; never prints or logs secrets.
- Never modifies ai_sqg_dev_admin password, ai_sqg_owner, ai_sqg_test_client, pg_hba.conf, or any table data.
- Refuses to write any .dpapi file unless verified original backups exist in dpapi-backup-*.
- Evaluates direct high privileges (SUPERUSER/CREATEDB/CREATEROLE/REPLICATION/BYPASSRLS), transitive role
  memberships, INHERIT / SET ROLE / ADMIN OPTION capabilities, and database ACLs via aclexplode() to cleanly
  distinguish PostgreSQL default PUBLIC CONNECT from explicit/inherited cross-DB grants, ownership, and CREATE.
- Preflight mode (--mode preflight-admin) verifies existing ai_sqg_dev_admin login and inspects cluster/roles
  WITHOUT rotating any PostgreSQL password; rotation requires explicit --mode rotate-dev-roles --confirm-dev-rotation.
"""
from pathlib import Path
import argparse
import ctypes as C
from datetime import datetime, timezone
import getpass
import hashlib
import json
import os
import secrets
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import postgres_dev as pg  # noqa: E402

SECRET = ROOT / "artifacts/local-secrets/postgres-dev"
DATA_DIR = (ROOT / "artifacts/postgres-dev/data").resolve()
BIN = ROOT / "artifacts/tools/postgresql18/pgsql/bin"
EVIDENCE = ROOT / "artifacts/verification/dgx-ai"
EVIDENCE.mkdir(parents=True, exist_ok=True)

DEV_ROLES = {
    "dev-engineer": "ai_sqg_p1_engineer",
    "dev-reviewer": "ai_sqg_p1_reviewer",
    "dev-observer": "ai_sqg_p1_observer",
    "dev-acceptance": "ai_sqg_p1_acceptance",
    "dev-release": "ai_sqg_p1_release",
}
ROTATABLE_ROLES = list(DEV_ROLES.values()) + ["ai_sqg_app"]
FORBIDDEN_PARENT_ROLES = {"ai_sqg_dev_admin", "ai_sqg_owner"}
DPAPI_FILES = [
    "ai_sqg_app.dpapi",
    "ai_sqg_dev_admin.dpapi",
    "ai_sqg_test_client.dpapi",
    "connection-profile.dpapi",
    "phase1-logins.dpapi",
]

MEMBERSHIP_CTE_SQL = """
WITH RECURSIVE m AS (
    SELECT
        r_mem.rolname AS member_role,
        r_par.rolname AS granted_role,
        am.roleid AS granted_oid,
        am.inherit_option,
        am.set_option,
        am.admin_option,
        1 AS depth,
        ARRAY[am.member, am.roleid] AS path
    FROM pg_auth_members am
    JOIN pg_roles r_mem ON r_mem.oid = am.member
    JOIN pg_roles r_par ON r_par.oid = am.roleid
    WHERE r_mem.rolname LIKE 'ai_sqg_%'
    UNION ALL
    SELECT
        m.member_role,
        r_par.rolname AS granted_role,
        am.roleid AS granted_oid,
        (m.inherit_option AND am.inherit_option) AS inherit_option,
        (m.set_option OR am.set_option) AS set_option,
        am.admin_option,
        m.depth + 1,
        m.path || am.roleid
    FROM m
    JOIN pg_auth_members am ON am.member = m.granted_oid
    JOIN pg_roles r_par ON r_par.oid = am.roleid
    WHERE NOT (am.roleid = ANY(m.path)) AND m.depth < 16
)
SELECT
    m.member_role,
    m.granted_role,
    m.inherit_option,
    m.set_option,
    m.admin_option,
    m.depth,
    p.rolsuper,
    p.rolcreatedb,
    p.rolcreaterole,
    p.rolreplication,
    p.rolbypassrls
FROM m
JOIN pg_roles p ON p.oid = m.granted_oid
ORDER BY m.member_role, m.depth, m.granted_role
""".strip()

DB_PRIV_SQL = """
SELECT
    r.rolname,
    d.datname,
    (d.datdba = r.oid) AS is_owner,
    has_database_privilege(r.oid, d.oid, 'CONNECT') AS has_connect,
    has_database_privilege(r.oid, d.oid, 'CREATE') AS has_create,
    has_database_privilege(r.oid, d.oid, 'TEMPORARY') AS has_temp,
    EXISTS (
        SELECT 1
        FROM aclexplode(COALESCE(d.datacl, acldefault('d'::"char", d.datdba))) a
        WHERE a.grantee = 0 AND a.privilege_type = 'CONNECT'
    ) AS public_connect,
    EXISTS (
        SELECT 1
        FROM aclexplode(COALESCE(d.datacl, acldefault('d'::"char", d.datdba))) a
        WHERE a.grantee = r.oid AND a.privilege_type = 'CONNECT'
    ) AS explicit_connect,
    EXISTS (
        SELECT 1
        FROM aclexplode(COALESCE(d.datacl, acldefault('d'::"char", d.datdba))) a
        WHERE a.grantee = r.oid AND a.privilege_type = 'CREATE'
    ) AS explicit_create,
    EXISTS (
        SELECT 1
        FROM aclexplode(COALESCE(d.datacl, acldefault('d'::"char", d.datdba))) a
        WHERE a.grantee = r.oid AND a.privilege_type = 'TEMPORARY'
    ) AS explicit_temp
FROM pg_roles r
CROSS JOIN pg_database d
WHERE r.rolname LIKE 'ai_sqg_%' AND NOT d.datistemplate
ORDER BY r.rolname, d.datname
""".strip()


def classify_database_privilege(priv: dict) -> str:
    """Classify a role's privilege on a database, separating PostgreSQL default PUBLIC CONNECT
    from explicit grants, inherited grants, ownership, and operational (CREATE) rights.
    """
    is_owner = bool(priv.get("isOwner"))
    has_connect = bool(priv.get("connect"))
    has_create = bool(priv.get("create"))
    public_connect = bool(priv.get("publicConnect"))
    explicit_connect = bool(priv.get("explicitConnect"))
    explicit_create = bool(priv.get("explicitCreate"))
    explicit_temp = bool(priv.get("explicitTemp"))

    if is_owner:
        return "database_owner"
    if has_create or explicit_create:
        return "operational_create"
    if explicit_temp:
        return "explicit_temp_grant"
    if explicit_connect:
        return "explicit_connect_grant"
    if has_connect and not public_connect:
        return "inherited_connect_grant"
    if has_connect and public_connect:
        return "default_public_connect_only"
    return "no_connect"


def validate_target_roles(
    roles: dict[str, dict],
    memberships: dict[str, list[dict]],
    db_privileges: dict[str, list[dict]],
    rotatable_roles: list[str] | None = None,
) -> list[dict]:
    """Validate that every target DEV role is strictly non-admin with no privileged inheritance,
    no privileged SET ROLE capability, and no unauthorized cross-environment database grants.

    Returns informational notes (e.g. default PostgreSQL PUBLIC CONNECT on maintenance DBs).
    """
    targets = rotatable_roles if rotatable_roles is not None else ROTATABLE_ROLES
    notes: list[dict] = []
    for role in targets:
        if role not in roles:
            raise RuntimeError(f"Expected DEV role missing: {role}")
        info = roles[role]

        # 1. Direct high-privilege prohibition (INHERIT=True alone is NOT an admin privilege).
        high_privs = [
            flag
            for flag in ("super", "createDb", "createRole", "replication", "bypassRls")
            if info.get(flag)
        ]
        if not info.get("canLogin") or high_privs:
            raise RuntimeError(
                f"Role {role} failed strict non-admin direct privilege guard: canLogin={info.get('canLogin')}, highPrivs={high_privs}"
            )

        # 2. Transitive role membership, effective inheritance, and SET ROLE capability check.
        for mem in memberships.get(role, []):
            parent = mem["grantedRole"]
            parent_high = [
                flag
                for flag in ("super", "createDb", "createRole", "replication", "bypassRls")
                if mem.get(flag)
            ]
            effective_inherit = bool(info.get("inherit") and mem.get("inheritOption"))
            can_set_role = bool(mem.get("setOption"))
            has_admin_opt = bool(mem.get("adminOption"))

            if parent_high:
                raise RuntimeError(
                    f"Role {role} has membership in high-privilege role {parent} ({parent_high}; "
                    f"effectiveInherit={effective_inherit}, setRole={can_set_role}, adminOption={has_admin_opt})"
                )
            if parent in FORBIDDEN_PARENT_ROLES or parent.startswith("pg_") or not parent.startswith("ai_sqg_"):
                raise RuntimeError(
                    f"Role {role} has forbidden or cross-environment role membership in {parent} "
                    f"(effectiveInherit={effective_inherit}, setRole={can_set_role}, adminOption={has_admin_opt})"
                )
            if has_admin_opt:
                raise RuntimeError(f"Role {role} has unexpected ADMIN OPTION on {parent}")

        # 3. Database ACL check: distinguish PostgreSQL default PUBLIC CONNECT from real grants/operations.
        for priv in db_privileges.get(role, []):
            dbname = priv["database"]
            classification = classify_database_privilege(priv)
            is_ai_sqg_db = dbname.startswith("ai_sqg_")

            if classification == "database_owner":
                raise RuntimeError(f"Role {role} unexpectedly owns database: {dbname}")
            if classification == "operational_create":
                raise RuntimeError(f"Role {role} has operational CREATE privilege on database: {dbname}")
            if not is_ai_sqg_db:
                if classification in ("explicit_connect_grant", "inherited_connect_grant", "explicit_temp_grant"):
                    raise RuntimeError(
                        f"Role {role} has unauthorized cross-database privilege ({classification}) on non-AI-SQG database: {dbname}"
                    )
                if classification == "default_public_connect_only":
                    notes.append({
                        "role": role,
                        "database": dbname,
                        "classification": classification,
                        "detail": "CONNECT comes solely from PostgreSQL default PUBLIC ACL (no explicit grant, no CREATE, no ownership).",
                    })
    return notes


def load_libpq():
    lib = C.CDLL(str(BIN / "libpq.dll"))
    lib.PQconnectdbParams.argtypes = [C.POINTER(C.c_char_p), C.POINTER(C.c_char_p), C.c_int]
    lib.PQconnectdbParams.restype = C.c_void_p
    lib.PQstatus.argtypes = [C.c_void_p]
    lib.PQstatus.restype = C.c_int
    lib.PQfinish.argtypes = [C.c_void_p]
    lib.PQexec.argtypes = [C.c_void_p, C.c_char_p]
    lib.PQexec.restype = C.c_void_p
    lib.PQresultStatus.argtypes = [C.c_void_p]
    lib.PQresultStatus.restype = C.c_int
    lib.PQntuples.argtypes = [C.c_void_p]
    lib.PQntuples.restype = C.c_int
    lib.PQnfields.argtypes = [C.c_void_p]
    lib.PQnfields.restype = C.c_int
    lib.PQgetisnull.argtypes = [C.c_void_p, C.c_int, C.c_int]
    lib.PQgetisnull.restype = C.c_int
    lib.PQgetvalue.argtypes = [C.c_void_p, C.c_int, C.c_int]
    lib.PQgetvalue.restype = C.c_char_p
    lib.PQclear.argtypes = [C.c_void_p]
    lib.PQencryptPasswordConn.argtypes = [C.c_void_p, C.c_char_p, C.c_char_p, C.c_char_p]
    lib.PQencryptPasswordConn.restype = C.c_void_p
    lib.PQfreemem.argtypes = [C.c_void_p]
    return lib


def connect_pg(lib, dbname: str, user: str, password: str):
    keys = (C.c_char_p * 8)(b"host", b"port", b"dbname", b"user", b"password", b"connect_timeout", b"application_name", None)
    vals = (C.c_char_p * 8)(b"127.0.0.1", b"5432", dbname.encode(), user.encode(), password.encode(), b"5", b"AI-SQG-DPAPI-Recovery", None)
    conn = lib.PQconnectdbParams(keys, vals, 0)
    if not conn or lib.PQstatus(conn) != 0:
        if conn:
            lib.PQfinish(conn)
        return None
    return conn


def query_sql(lib, conn, sql: str) -> list[list[str | None]]:
    res = lib.PQexec(conn, sql.encode("utf-8"))
    try:
        st = lib.PQresultStatus(res) if res else -1
        if st not in (1, 2):
            raise RuntimeError(f"PostgreSQL statement failed (status={st}); no secret printed.")
        rows = []
        if st == 2:
            nt = lib.PQntuples(res)
            nf = lib.PQnfields(res)
            for i in range(nt):
                row = []
                for j in range(nf):
                    if lib.PQgetisnull(res, i, j):
                        row.append(None)
                    else:
                        row.append(lib.PQgetvalue(res, i, j).decode("utf-8"))
                rows.append(row)
        return rows
    finally:
        if res:
            lib.PQclear(res)


def require_backup() -> tuple[Path, dict[str, str]]:
    backups = sorted(p for p in SECRET.glob("dpapi-backup-*") if p.is_dir())
    if not backups:
        raise RuntimeError("No dpapi-backup-* directory found; refusing to modify any .dpapi file.")
    latest = backups[-1]
    hashes = {}
    for name in DPAPI_FILES:
        bp = latest / name
        if not bp.exists() or bp.stat().st_size == 0:
            raise RuntimeError(f"Backup missing or empty: {bp}; refusing to proceed.")
        hashes[name] = hashlib.sha256(bp.read_bytes()).hexdigest()
    return latest, hashes


def verify_isolated_cluster(lib, conn) -> dict:
    data_dir = Path(query_sql(lib, conn, "SHOW data_directory")[0][0]).resolve()
    listen = query_sql(lib, conn, "SHOW listen_addresses")[0][0]
    port = query_sql(lib, conn, "SHOW port")[0][0]
    version = query_sql(lib, conn, "SHOW server_version")[0][0]
    cur_user = query_sql(lib, conn, "SELECT current_user")[0][0]
    cur_db = query_sql(lib, conn, "SELECT current_database()")[0][0]

    if os.path.normcase(str(data_dir)) != os.path.normcase(str(DATA_DIR)):
        raise RuntimeError(f"Refusing non-AI-SQG cluster: {data_dir} != {DATA_DIR}")
    if listen != "127.0.0.1" or str(port) != "5432":
        raise RuntimeError(f"Refusing non-loopback endpoint: {listen}:{port}")
    if cur_user != "ai_sqg_dev_admin" or cur_db != "ai_sqg_phase1_dev":
        raise RuntimeError(f"Unexpected session identity/database: {cur_user}@{cur_db}")

    hba_lines = [ln.strip() for ln in (DATA_DIR / "pg_hba.conf").read_text(encoding="utf-8").splitlines() if ln.strip() and not ln.strip().startswith("#")]
    if hba_lines != ["host all all 127.0.0.1/32 scram-sha-256"]:
        raise RuntimeError(f"Unexpected pg_hba.conf: {hba_lines}")

    dbs = [r[0] for r in query_sql(lib, conn, "SELECT datname FROM pg_database WHERE NOT datistemplate ORDER BY datname")]
    allowed_db_prefixes = ("postgres", "ai_sqg_")
    if any(not d.startswith(allowed_db_prefixes) for d in dbs):
        raise RuntimeError(f"Refusing cluster containing non-AI-SQG databases: {dbs}")

    role_rows = query_sql(
        lib,
        conn,
        "SELECT rolname, rolcanlogin, rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls, rolinherit "
        "FROM pg_roles WHERE rolname LIKE 'ai_sqg_%' ORDER BY rolname",
    )
    roles = {
        r[0]: {
            "canLogin": r[1] == "t",
            "super": r[2] == "t",
            "createDb": r[3] == "t",
            "createRole": r[4] == "t",
            "replication": r[5] == "t",
            "bypassRls": r[6] == "t",
            "inherit": r[7] == "t",
        }
        for r in role_rows
    }

    mem_rows = query_sql(lib, conn, MEMBERSHIP_CTE_SQL)
    memberships: dict[str, list[dict]] = {name: [] for name in roles}
    for r in mem_rows:
        memberships.setdefault(r[0], []).append({
            "grantedRole": r[1],
            "inheritOption": r[2] == "t",
            "setOption": r[3] == "t",
            "adminOption": r[4] == "t",
            "depth": int(r[5]),
            "super": r[6] == "t",
            "createDb": r[7] == "t",
            "createRole": r[8] == "t",
            "replication": r[9] == "t",
            "bypassRls": r[10] == "t",
        })

    priv_rows = query_sql(lib, conn, DB_PRIV_SQL)
    db_privileges: dict[str, list[dict]] = {name: [] for name in roles}
    for r in priv_rows:
        entry = {
            "database": r[1],
            "isOwner": r[2] == "t",
            "connect": r[3] == "t",
            "create": r[4] == "t",
            "temp": r[5] == "t",
            "publicConnect": r[6] == "t",
            "explicitConnect": r[7] == "t",
            "explicitCreate": r[8] == "t",
            "explicitTemp": r[9] == "t",
        }
        entry["classification"] = classify_database_privilege(entry)
        db_privileges.setdefault(r[0], []).append(entry)

    public_connect_notes = validate_target_roles(roles, memberships, db_privileges, ROTATABLE_ROLES)

    active = query_sql(
        lib,
        conn,
        "SELECT datname, usename, application_name, client_addr::text, state "
        "FROM pg_stat_activity WHERE pid <> pg_backend_pid() AND usename IS NOT NULL ORDER BY pid",
    )
    return {
        "utc": datetime.now(timezone.utc).isoformat(),
        "dataDirectory": str(data_dir),
        "endpoint": f"{listen}:{port}",
        "serverVersion": version,
        "verifiedAdminRole": cur_user,
        "adminPasswordChanged": False,
        "pgHbaVerified": hba_lines,
        "databases": dbs,
        "aiSqgRoles": roles,
        "roleMemberships": memberships,
        "databasePrivileges": {
            role: [p for p in privs if p["connect"] or p["create"] or p["isOwner"]]
            for role, privs in db_privileges.items()
        },
        "defaultPublicConnectNotes": public_connect_notes,
        "rotatableDevRoles": ROTATABLE_ROLES,
        "untouchedRoles": [r for r in roles if r not in ROTATABLE_ROLES],
        "otherActiveSessions": [
            {"database": r[0], "user": r[1], "app": r[2], "client": r[3], "state": r[4]} for r in active
        ],
    }


def prompt_masked(prompt_text: str, use_gui: bool) -> str:
    if use_gui:
        import tkinter as tk
        from tkinter import simpledialog
        root = tk.Tk()
        root.withdraw()
        try:
            val = simpledialog.askstring("AI-SQG DEV 安全輸入", prompt_text, show="*", parent=root)
        finally:
            root.destroy()
        if not val:
            raise SystemExit("Cancelled; no files modified.")
        return val
    val = getpass.getpass(prompt_text + " ")
    if not val:
        raise SystemExit("Empty input; no files modified.")
    return val


def atomic_write(path: Path, data: bytes):
    tmp = path.with_suffix(path.suffix + ".tmp")
    tmp.write_bytes(data)
    tmp.replace(path)


def cmd_check():
    ok_count = 0
    for name in DPAPI_FILES:
        p = SECRET / name
        if not p.exists():
            print(f"MISSING {name}")
            continue
        try:
            plain = pg.dpapi(p.read_bytes(), decrypt=True)
            print(f"OK      {name} (plaintext len={len(plain)})")
            ok_count += 1
        except Exception:
            print(f"FAIL    {name} (DPAPI cannot decrypt under current master key)")
    print(f"Summary: {ok_count}/{len(DPAPI_FILES)} decryptable.")
    return 0 if ok_count == len(DPAPI_FILES) else 1


def cmd_preflight_admin(use_gui: bool):
    bak, bak_hashes = require_backup()
    print(f"Verified backup directory: {bak.name} (5/5 original .dpapi files intact)")
    admin_pwd = prompt_masked("請輸入現有 PostgreSQL DEV 管理員 (ai_sqg_dev_admin) 密碼（僅驗證與重綁 DPAPI，不變更 DB 密碼）：", use_gui)
    lib = load_libpq()
    conn = connect_pg(lib, "ai_sqg_phase1_dev", "ai_sqg_dev_admin", admin_pwd)
    if not conn:
        raise SystemExit("ERROR: ai_sqg_dev_admin 驗證失敗（密碼錯誤或 127.0.0.1:5432 不可達）；未修改任何檔案或資料庫。")
    try:
        info = verify_isolated_cluster(lib, conn)
        # Re-encrypt ONLY ai_sqg_dev_admin.dpapi (existing unchanged password) and connection-profile.dpapi.
        # ZERO PostgreSQL ALTER ROLE statements are executed in preflight mode.
        atomic_write(SECRET / "ai_sqg_dev_admin.dpapi", pg.dpapi(admin_pwd.encode("utf-8")))
        profile = {
            "schemaVersion": "1.0",
            "host": "127.0.0.1",
            "port": "5432",
            "maintenanceDatabase": "postgres",
            "applicationDatabase": "ai_sqg_dev",
            "applicationRole": "ai_sqg_app",
        }
        atomic_write(SECRET / "connection-profile.dpapi", pg.dpapi(json.dumps(profile).encode("utf-8")))
        info["backupDirectory"] = str(bak)
        info["backupSha256"] = bak_hashes
        info["reboundFiles"] = ["ai_sqg_dev_admin.dpapi", "connection-profile.dpapi"]
        info["pendingRotationFiles"] = ["phase1-logins.dpapi", "ai_sqg_app.dpapi"]
        info["rotationExecuted"] = False
        (EVIDENCE / "dpapi-preflight.json").write_text(json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")
        print("PASS: 現有 ai_sqg_dev_admin 登入驗證成功（未變更密碼）。")
        print(f"PASS: 叢集隔離、角色繼承／SET ROLE 與資料庫 ACL 稽核通過 ({info['dataDirectory']} / {info['endpoint']} / PG {info['serverVersion']})")
        if info["defaultPublicConnectNotes"]:
            print(f"INFO: 偵測到 {len(info['defaultPublicConnectNotes'])} 筆 PostgreSQL 預設 PUBLIC CONNECT 紀錄（非額外授權、無 CREATE/擁有權，已記載於報告）。")
        print("PASS: 已以現行 DPAPI 重綁 ai_sqg_dev_admin.dpapi 與 connection-profile.dpapi。")
        print(f"INFO: 尚未執行任何角色密碼輪替；待最終確認後僅輪替 6 個非管理員 DEV 角色：{', '.join(ROTATABLE_ROLES)}")
        print(f"INFO: 檢查報告已寫入 {EVIDENCE / 'dpapi-preflight.json'}（不含任何密碼）。")
        return 0
    finally:
        lib.PQfinish(conn)


def cmd_rotate_dev_roles(confirm: bool):
    if not confirm:
        raise SystemExit("Refused: explicit --confirm-dev-rotation is required after Owner final confirmation.")
    bak, bak_hashes = require_backup()
    staged_phase1 = SECRET / "phase1-logins.dpapi.staged"
    staged_app = SECRET / "ai_sqg_app.dpapi.staged"
    if staged_phase1.exists() or staged_app.exists():
        raise SystemExit("Refused: leftover .staged recovery file found; inspect before retrying.")

    admin_pwd = pg.dpapi((SECRET / "ai_sqg_dev_admin.dpapi").read_bytes(), decrypt=True).decode("utf-8")
    lib = load_libpq()
    conn = connect_pg(lib, "ai_sqg_phase1_dev", "ai_sqg_dev_admin", admin_pwd)
    if not conn:
        raise SystemExit("ERROR: Cannot authenticate with DPAPI-bound ai_sqg_dev_admin. Run --mode preflight-admin first.")
    try:
        info = verify_isolated_cluster(lib, conn)
        query_sql(lib, conn, "BEGIN")
        try:
            new_profiles = {}
            for subject, role in DEV_ROLES.items():
                pwd = secrets.token_urlsafe(48)
                ptr = lib.PQencryptPasswordConn(conn, pwd.encode("ascii"), role.encode("ascii"), b"scram-sha-256")
                if not ptr:
                    raise RuntimeError(f"SCRAM verifier generation failed for {role}")
                try:
                    verifier = C.string_at(ptr).decode("ascii")
                finally:
                    lib.PQfreemem(ptr)
                query_sql(lib, conn, f"ALTER ROLE {role} PASSWORD '{verifier}'")
                new_profiles[subject] = {"Role": role, "Password": pwd}

            app_pwd = secrets.token_urlsafe(48)
            ptr = lib.PQencryptPasswordConn(conn, app_pwd.encode("ascii"), b"ai_sqg_app", b"scram-sha-256")
            if not ptr:
                raise RuntimeError("SCRAM verifier generation failed for ai_sqg_app")
            try:
                app_verifier = C.string_at(ptr).decode("ascii")
            finally:
                lib.PQfreemem(ptr)
            query_sql(lib, conn, f"ALTER ROLE ai_sqg_app PASSWORD '{app_verifier}'")

            staged_phase1.write_bytes(pg.dpapi(json.dumps(new_profiles).encode("utf-8")))
            staged_app.write_bytes(pg.dpapi(app_pwd.encode("ascii")))
            query_sql(lib, conn, "COMMIT")
        except Exception:
            try:
                query_sql(lib, conn, "ROLLBACK")
            except Exception:
                pass
            staged_phase1.unlink(missing_ok=True)
            staged_app.unlink(missing_ok=True)
            raise

        # Promote staged DPAPI files atomically after PostgreSQL COMMIT succeeded.
        staged_phase1.replace(SECRET / "phase1-logins.dpapi")
        staged_app.replace(SECRET / "ai_sqg_app.dpapi")

        # Verify fresh SCRAM connections for all 6 rotated DEV roles + unchanged admin.
        verified = []
        loaded = json.loads(pg.dpapi((SECRET / "phase1-logins.dpapi").read_bytes(), decrypt=True).decode("utf-8"))
        for subject, entry in loaded.items():
            c2 = connect_pg(lib, "ai_sqg_phase1_dev", entry["Role"], entry["Password"])
            if not c2:
                raise RuntimeError(f"Post-rotation login failed for {entry['Role']}")
            lib.PQfinish(c2)
            verified.append(entry["Role"])
        app_loaded = pg.dpapi((SECRET / "ai_sqg_app.dpapi").read_bytes(), decrypt=True).decode("ascii")
        c_app = connect_pg(lib, "ai_sqg_dev", "ai_sqg_app", app_loaded)
        if not c_app:
            raise RuntimeError("Post-rotation login failed for ai_sqg_app")
        lib.PQfinish(c_app)
        verified.append("ai_sqg_app")

        c_adm = connect_pg(lib, "ai_sqg_phase1_dev", "ai_sqg_dev_admin", admin_pwd)
        if not c_adm:
            raise RuntimeError("Admin re-verification failed")
        lib.PQfinish(c_adm)

        receipt = {
            "utc": datetime.now(timezone.utc).isoformat(),
            "status": "completed",
            "backupDirectory": str(bak),
            "backupSha256": bak_hashes,
            "endpoint": info["endpoint"],
            "dataDirectory": info["dataDirectory"],
            "adminPasswordChanged": False,
            "pgHbaChanged": False,
            "rotatedRoles": ROTATABLE_ROLES,
            "untouchedRoles": info["untouchedRoles"],
            "verifiedLogins": verified + ["ai_sqg_dev_admin"],
        }
        (EVIDENCE / "dpapi-rotation-receipt.json").write_text(json.dumps(receipt, ensure_ascii=False, indent=2), encoding="utf-8")
        print("SUCCESS: 6 個非管理員 DEV 角色輪替並重新 DPAPI 加密完成，全部登入實測通過；ai_sqg_dev_admin 未異動。")
        return 0
    finally:
        lib.PQfinish(conn)


def main():
    parser = argparse.ArgumentParser(description="AI-SQG local DEV DPAPI preflight & controlled recovery")
    parser.add_argument("--mode", choices=["decrypt-check", "preflight-admin", "rotate-dev-roles"], required=True)
    parser.add_argument("--gui", action="store_true", help="Use masked Tkinter dialog instead of TTY getpass")
    parser.add_argument("--confirm-dev-rotation", action="store_true", help="Required explicit confirmation for DEV role rotation")
    args = parser.parse_args()
    if args.mode == "decrypt-check":
        raise SystemExit(cmd_check())
    if args.mode == "preflight-admin":
        raise SystemExit(cmd_preflight_admin(args.gui))
    raise SystemExit(cmd_rotate_dev_roles(args.confirm_dev_rotation))


if __name__ == "__main__":
    main()
