"""Owner-operated, masked local DEV password rotation; no password CLI or logs.

Run with pythonw.exe. Only --check is noninteractive and strictly read-only.
Recovery files contain DPAPI ciphertext, never plaintext. No production endpoints.
"""
import ctypes as C
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import sys
import tkinter as tk
from tkinter import messagebox

from postgres_dev import ADMIN, DEV, SECRET, Connection, dpapi

STATUS = DEV / 'owner-password-status.json'
TARGET = SECRET / (ADMIN + '.dpapi')
OLD = SECRET / 'owner-rotation-old.dpapi'
PENDING = SECRET / 'owner-rotation-new.dpapi'
LOCK = SECRET / 'owner-rotation.lock'


def status(state, **fields):
    # Fixed status keys only; exceptions, SQL and secrets must never be serialized.
    result = {'state': state, 'utc': datetime.now(timezone.utc).isoformat(),
              'role': ADMIN, 'endpoint': '127.0.0.1:5432', **fields}
    temporary = STATUS.with_suffix('.tmp')
    temporary.write_text(json.dumps(result, indent=2), encoding='utf-8')
    os.replace(temporary, STATUS)


def audit():
    with Connection() as c:
        expected = (DEV / 'data').resolve().as_posix().lower()
        actual = c.sql('SHOW data_directory')[0][0].replace('\\', '/').lower()
        if actual != expected or c.sql('SHOW cluster_name') != [['AI-SQG DEV']]:
            raise RuntimeError('Wrong local cluster')
        if c.sql('SHOW log_statement') != [['none']] or c.sql('SHOW log_min_error_statement') != [['panic']]:
            raise RuntimeError('Sensitive operation logging guard failed')
        for setting, expected_value in (('log_min_duration_statement','-1'),
                                        ('log_min_duration_sample','-1'),
                                        ('log_transaction_sample_rate','0')):
            if c.sql('SHOW ' + setting) != [[expected_value]]:
                raise RuntimeError('Statement sampling guard failed')
        if c.sql("SELECT 1 FROM pg_extension WHERE extname='pgaudit'"):
            raise RuntimeError('Audit extension requires separate sensitive logging review')
        if c.sql('SHOW listen_addresses') != [['127.0.0.1']]:
            raise RuntimeError('Local-only guard failed')
        if c.sql('SHOW password_encryption') != [['scram-sha-256']]:
            raise RuntimeError('SCRAM guard failed')
        roles = c.sql("SELECT rolname,rolcanlogin,rolsuper,rolcreatedb,rolcreaterole,rolreplication,rolbypassrls FROM pg_roles WHERE rolname NOT LIKE 'pg_%' ORDER BY rolname")
        if c.sql("SELECT rolcanlogin,rolsuper FROM pg_roles WHERE rolname='ai_sqg_dev_admin'") != [['t','t']]:
            raise RuntimeError('Administrator privileges changed')
        if c.sql("SELECT rolcanlogin,rolsuper,rolcreatedb,rolcreaterole,rolreplication,rolbypassrls FROM pg_roles WHERE rolname='ai_sqg_app'") != [['t','f','f','f','f','f']]:
            raise RuntimeError('Application privilege guard failed')
        # Membership may confer privileges even when direct role flags are safe.
        if c.sql("SELECT 1 FROM pg_auth_members WHERE member=(SELECT oid FROM pg_roles WHERE rolname='ai_sqg_app')"):
            raise RuntimeError('Unexpected application role membership')
        version = c.sql('SHOW server_version')[0][0]
    with Connection('ai_sqg_dev', 'ai_sqg_app') as c:
        app = c.sql("SELECT current_user,has_database_privilege(current_user,'ai_sqg_dev','CONNECT'),has_schema_privilege(current_user,'governance','USAGE')")
        if app != [['ai_sqg_app','t','f']]:
            raise RuntimeError('Application connection or least privilege changed')
    return {'serverVersion': version, 'roles': roles, 'adminConnection': 'passed',
            'applicationConnection': 'passed', 'applicationGovernanceAccess': 'denied'}


def valid_password(first, second):
    return first == second and '\x00' not in first and '\n' not in first and '\r' not in first


def rotate(password):
    """Called only by Owner's explicit GUI submit; retains encrypted recovery on doubt."""
    if OLD.exists() or PENDING.exists():
        raise RuntimeError('Unresolved encrypted recovery files exist')
    lock_fd = os.open(LOCK, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    os.close(lock_fd)
    c = None
    verified = False
    try:
        audit()
        old_blob = TARGET.read_bytes()
        old_password = dpapi(old_blob, decrypt=True).decode('utf-8')
        if password == old_password:
            raise RuntimeError('New password must be different')
        new_blob = dpapi(password.encode('utf-8'))
        OLD.write_bytes(old_blob)
        PENDING.write_bytes(new_blob)
        c = Connection()
        pointer = c.lib.PQencryptPasswordConn(c.handle, password.encode('utf-8'), ADMIN.encode(), b'scram-sha-256')
        if not pointer:
            raise RuntimeError('SCRAM generation failed')
        try:
            verifier = C.string_at(pointer).decode('ascii')
        finally:
            c.lib.PQfreemem(pointer)
        c.sql('BEGIN')
        c.sql('SET LOCAL log_statement = none')
        c.sql('SET LOCAL log_min_error_statement = panic')
        c.sql('ALTER ROLE ' + ADMIN + " PASSWORD '" + verifier + "'", sensitive=True)
        os.replace(PENDING, TARGET)
        c.sql('COMMIT', sensitive=True)
        result = audit()  # Fresh admin + app sessions use the updated protected file.
        verified = True
        OLD.unlink()
        status('completed', ownerSubmitted=True, **result)
    except Exception:
        if c:
            try:
                c.sql('ROLLBACK', sensitive=True)
            except Exception:
                pass
        # Resolve an interrupted/ambiguous COMMIT by fresh authentication only.
        # Never issue a second password change without Owner interaction.
        recovered = False
        for candidate in (TARGET, OLD, PENDING):
            if not candidate.exists():
                continue
            try:
                blob = candidate.read_bytes()
                with Connection(password_override=dpapi(blob, decrypt=True).decode('utf-8')):
                    pass
                if candidate != TARGET:
                    repair = SECRET / 'owner-rotation-repair.dpapi'
                    repair.write_bytes(blob)
                    os.replace(repair, TARGET)
                recovered = True
                break
            except Exception:
                continue
        status('verification-incomplete' if recovered else 'manual-recovery-required',
               ownerSubmitted=True, controlledLoginRecovered=recovered)
        raise RuntimeError('Rotation requires review; no secret was logged') from None
    finally:
        if c:
            c.close()
        LOCK.unlink(missing_ok=True)
        if verified:
            PENDING.unlink(missing_ok=True)


def main():
    if sys.argv[1:] == ['--check']:
        print(json.dumps(audit(), ensure_ascii=False))
        return
    if sys.argv[1:]:
        raise RuntimeError('No password arguments accepted')
    root = tk.Tk()
    root.title('AI-SQG DEV — Owner 管理員密碼設定')
    root.resizable(False, False)
    root.attributes('-topmost', True)
    frame = tk.Frame(root, padx=24, pady=20)
    frame.pack()
    tk.Label(frame, text='僅限本機 DEV：127.0.0.1:5432\n管理員：ai_sqg_dev_admin\n請 Owner 親自輸入；不會變更 ai_sqg_app 密碼。', justify='left').pack(anchor='w')
    tk.Label(frame, text='新密碼').pack(anchor='w', pady=(16, 3))
    first = tk.Entry(frame, show='●', width=48, exportselection=False)
    first.pack()
    tk.Label(frame, text='再次輸入新密碼').pack(anchor='w', pady=(10, 3))
    second = tk.Entry(frame, show='●', width=48, exportselection=False)
    second.pack()
    note = tk.Label(frame, text='尚未變更密碼。按「設定並驗證」才會執行。', wraplength=440)
    note.pack(pady=14)

    def cancel():
        first.delete(0, tk.END)
        second.delete(0, tk.END)
        status('cancelled', ownerSubmitted=False)
        root.destroy()

    def submit():
        password = first.get()
        confirmation = second.get()
        if not valid_password(password, confirmation):
            messagebox.showwarning('請重新輸入', '兩次密碼須相同，不可包含換行或空字元。', parent=root)
            return
        first.delete(0, tk.END)
        second.delete(0, tk.END)
        apply.configure(state='disabled')
        cancel_button.configure(state='disabled')
        root.protocol('WM_DELETE_WINDOW', lambda: None)
        note.configure(text='正在更新加密設定並驗證管理員及應用帳號，請稍候。')
        root.update_idletasks()
        try:
            rotate(password)
            messagebox.showinfo('完成', 'Owner 密碼已更新；管理員及 ai_sqg_app 新連線驗證通過。\n密碼不會顯示或寫入報告。', parent=root)
        except Exception:
            messagebox.showerror('需要檢查', '未能確認全部步驟完成。請回到 Codex 要求檢查非秘密狀態紀錄；不要貼上密碼。\n不會自動再次重設密碼。', parent=root)
        finally:
            password = confirmation = None
            root.destroy()

    apply = tk.Button(frame, text='設定並驗證', command=submit)
    apply.pack(side='right')
    cancel_button = tk.Button(frame, text='取消（不變更）', command=cancel)
    cancel_button.pack(side='left')
    root.protocol('WM_DELETE_WINDOW', cancel)
    try:
        audit()
        if any(p.exists() for p in (LOCK, OLD, PENDING)):
            raise RuntimeError('Previous rotation needs recovery review')
        status('awaiting-owner-input', ownerSubmitted=False)
    except Exception:
        messagebox.showerror('前置檢查未通過', '未變更任何密碼。請先檢查本機登入、權限、服務及復原檔案。', parent=root)
        root.destroy()
        return
    root.after(400, lambda: root.attributes('-topmost', False))
    first.focus_set()
    root.mainloop()


if __name__ == '__main__':
    try:
        main()
    except Exception:
        # pythonw has no console; suppress traceback and any accidental secret output.
        sys.exit(1)
