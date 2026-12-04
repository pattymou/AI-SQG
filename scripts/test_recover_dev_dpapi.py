"""Non-destructive offline unit tests for scripts/recover-dev-dpapi.py safety guards."""
import importlib.util
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("recover_dev_dpapi", ROOT / "scripts/recover-dev-dpapi.py")
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)


def base_roles(app_inherit: bool = True):
    return {
        "ai_sqg_p1_engineer": {"canLogin": True, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": False, "inherit": False},
        "ai_sqg_p1_reviewer": {"canLogin": True, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": False, "inherit": False},
        "ai_sqg_p1_observer": {"canLogin": True, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": False, "inherit": False},
        "ai_sqg_p1_acceptance": {"canLogin": True, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": False, "inherit": False},
        "ai_sqg_p1_release": {"canLogin": True, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": False, "inherit": False},
        "ai_sqg_app": {"canLogin": True, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": False, "inherit": app_inherit},
    }


def priv(db, *, owner=False, connect=False, create=False, temp=False, pub_connect=False, exp_connect=False, exp_create=False, exp_temp=False):
    return {
        "database": db,
        "isOwner": owner,
        "connect": connect,
        "create": create,
        "temp": temp,
        "publicConnect": pub_connect,
        "explicitConnect": exp_connect,
        "explicitCreate": exp_create,
        "explicitTemp": exp_temp,
    }


def base_db_privs(postgres_public_connect: bool = False):
    return {
        "ai_sqg_p1_engineer": [
            priv("ai_sqg_phase1_dev", connect=True, exp_connect=True),
            priv("postgres", connect=postgres_public_connect, pub_connect=postgres_public_connect, temp=postgres_public_connect),
        ],
        "ai_sqg_p1_reviewer": [
            priv("ai_sqg_phase1_dev", connect=True, exp_connect=True),
            priv("postgres", connect=postgres_public_connect, pub_connect=postgres_public_connect),
        ],
        "ai_sqg_p1_observer": [
            priv("ai_sqg_phase1_dev", connect=True, exp_connect=True),
            priv("postgres", connect=postgres_public_connect, pub_connect=postgres_public_connect),
        ],
        "ai_sqg_p1_acceptance": [
            priv("ai_sqg_phase1_dev", connect=True, exp_connect=True),
            priv("postgres", connect=postgres_public_connect, pub_connect=postgres_public_connect),
        ],
        "ai_sqg_p1_release": [
            priv("ai_sqg_phase1_dev", connect=True, exp_connect=True),
            priv("postgres", connect=postgres_public_connect, pub_connect=postgres_public_connect),
        ],
        "ai_sqg_app": [
            priv("ai_sqg_dev", connect=True, exp_connect=True),
            priv("postgres", connect=postgres_public_connect, pub_connect=postgres_public_connect),
        ],
    }


def expect_reject(fn, label: str):
    try:
        fn()
    except RuntimeError as ex:
        print(f"PASS {label} -> rejected ({ex})")
        return
    raise AssertionError(f"FAIL {label}: expected RuntimeError")


def main():
    passed = 0

    def ok(label: str):
        nonlocal passed
        passed += 1
        print(f"PASS {label}")

    def rej(fn, label: str):
        nonlocal passed
        expect_reject(fn, label)
        passed += 1

    # 1. INHERIT=True without privileged memberships -> PASS
    notes0 = mod.validate_target_roles(base_roles(app_inherit=True), {}, base_db_privs(postgres_public_connect=False))
    assert notes0 == []
    ok("INHERIT=True without privileged memberships accepted")

    # 2. PostgreSQL 18 default PUBLIC CONNECT on postgres (no explicit grant / no CREATE / no ownership) -> PASS with audit notes
    notes_pub = mod.validate_target_roles(base_roles(app_inherit=True), {}, base_db_privs(postgres_public_connect=True))
    assert len(notes_pub) == 6 and all(n["classification"] == "default_public_connect_only" for n in notes_pub)
    ok("PostgreSQL default PUBLIC CONNECT on postgres classified as non-blocking note (6/6 roles)")

    # 3. Direct high-privilege flags still rejected
    for flag in ("super", "createDb", "createRole", "replication", "bypassRls"):
        r = base_roles()
        r["ai_sqg_app"][flag] = True
        rej(lambda r=r: mod.validate_target_roles(r, {}, base_db_privs()), f"Direct {flag}=True rejected")

    # 4. Inherited high-privilege role membership rejected
    mems = {
        "ai_sqg_app": [{
            "grantedRole": "ai_sqg_dev_admin", "inheritOption": True, "setOption": True, "adminOption": False,
            "depth": 1, "super": True, "createDb": True, "createRole": True, "replication": True, "bypassRls": True,
        }]
    }
    rej(lambda: mod.validate_target_roles(base_roles(True), mems, base_db_privs()), "Inherited superuser membership rejected")

    # 5. NOINHERIT role with SET ROLE to high-privilege role rejected
    mems_set = {
        "ai_sqg_p1_engineer": [{
            "grantedRole": "ai_sqg_elevated", "inheritOption": False, "setOption": True, "adminOption": False,
            "depth": 1, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": True,
        }]
    }
    rej(lambda: mod.validate_target_roles(base_roles(True), mems_set, base_db_privs()), "SET ROLE to BYPASSRLS parent rejected")

    # 6. Membership in pg_* built-in role or ai_sqg_owner or external role rejected
    for parent in ("pg_read_all_data", "ai_sqg_owner", "prod_reader"):
        mems_p = {
            "ai_sqg_app": [{
                "grantedRole": parent, "inheritOption": True, "setOption": False, "adminOption": False,
                "depth": 1, "super": False, "createDb": False, "createRole": False, "replication": False, "bypassRls": False,
            }]
        }
        rej(lambda mp=mems_p: mod.validate_target_roles(base_roles(True), mp, base_db_privs()), f"Membership in {parent} rejected")

    # 7. Explicit CONNECT grant on postgres (NOT default PUBLIC) -> REJECT
    priv_exp = base_db_privs(postgres_public_connect=True)
    priv_exp["ai_sqg_app"][1] = priv("postgres", connect=True, pub_connect=True, exp_connect=True)
    rej(lambda: mod.validate_target_roles(base_roles(True), {}, priv_exp), "Explicit CONNECT grant on postgres rejected")

    # 8. Inherited CONNECT grant on non-AI-SQG DB (publicConnect=False, connect=True) -> REJECT
    priv_inh = base_db_privs(postgres_public_connect=False)
    priv_inh["ai_sqg_app"][1] = priv("postgres", connect=True, pub_connect=False, exp_connect=False)
    rej(lambda: mod.validate_target_roles(base_roles(True), {}, priv_inh), "Inherited CONNECT grant on postgres rejected")

    # 9. Operational CREATE privilege on any DB (including ai_sqg_dev or postgres) -> REJECT
    priv_create_app = base_db_privs()
    priv_create_app["ai_sqg_app"][0] = priv("ai_sqg_dev", connect=True, exp_connect=True, create=True, exp_create=True)
    rej(lambda: mod.validate_target_roles(base_roles(True), {}, priv_create_app), "Operational CREATE on ai_sqg_dev rejected")

    priv_create_pg = base_db_privs(postgres_public_connect=True)
    priv_create_pg["ai_sqg_app"][1] = priv("postgres", connect=True, pub_connect=True, create=True)
    rej(lambda: mod.validate_target_roles(base_roles(True), {}, priv_create_pg), "Operational CREATE on postgres rejected")

    # 10. Database ownership on any DB -> REJECT
    priv_own = base_db_privs()
    priv_own["ai_sqg_app"][1] = priv("postgres", owner=True, connect=True, create=True)
    rej(lambda: mod.validate_target_roles(base_roles(True), {}, priv_own), "Ownership of postgres DB rejected")

    # 11. Explicit TEMPORARY grant on non-AI-SQG DB -> REJECT
    priv_tmp = base_db_privs(postgres_public_connect=True)
    priv_tmp["ai_sqg_app"][1] = priv("postgres", connect=True, pub_connect=True, temp=True, exp_temp=True)
    rej(lambda: mod.validate_target_roles(base_roles(True), {}, priv_tmp), "Explicit TEMPORARY grant on postgres rejected")

    # 12. Missing explicit confirmation flag refuses rotation
    try:
        mod.cmd_rotate_dev_roles(confirm=False)
        raise AssertionError("Expected SystemExit")
    except SystemExit as ex:
        assert "confirm-dev-rotation" in str(ex)
        ok("Rotation without --confirm-dev-rotation refused")

    print(f"ALL {passed}/{passed} NON-DESTRUCTIVE SAFETY GUARD TESTS PASSED.")


if __name__ == "__main__":
    main()
