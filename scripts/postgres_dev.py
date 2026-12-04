"""AI-SQG local DEV support. No password arguments, environment exports or plaintext files.

Windows DPAPI CurrentUser protects random secrets; initdb receives its password over a
local ACL-restricted named pipe. libpq receives credentials only in process memory.
Not an application adapter, production installer or a portable credential format.
"""
from pathlib import Path
import argparse
import base64
import ctypes as C
from ctypes import wintypes as W
import json
import os
import secrets
import subprocess
import threading
import uuid

ROOT = Path(__file__).resolve().parents[1]
BIN = ROOT / 'artifacts/tools/postgresql18/pgsql/bin'
DEV = ROOT / 'artifacts/postgres-dev'
SECRET = ROOT / 'artifacts/local-secrets/postgres-dev'
ADMIN = 'ai_sqg_dev_admin'


class Blob(C.Structure):
    _fields_ = [('size', W.DWORD), ('data', C.POINTER(C.c_ubyte))]


def dpapi(data, decrypt=False):
    crypt = C.WinDLL('crypt32', use_last_error=True)
    kernel = C.WinDLL('kernel32', use_last_error=True)
    kernel.LocalFree.argtypes = [W.HLOCAL]
    kernel.LocalFree.restype = W.HLOCAL
    buffer = C.create_string_buffer(data)
    source = Blob(len(data), C.cast(buffer, C.POINTER(C.c_ubyte)))
    target = Blob()
    if decrypt:
        ok = crypt.CryptUnprotectData(C.byref(source), None, None, None, None, 1, C.byref(target))
    else:
        ok = crypt.CryptProtectData(C.byref(source), 'AI-SQG local PostgreSQL DEV', None, None, None, 1, C.byref(target))
    if not ok:
        raise OSError('DPAPI operation failed; no secret was printed')
    try:
        return C.string_at(target.data, target.size)
    finally:
        C.memset(target.data, 0, target.size)
        kernel.LocalFree(C.cast(target.data, W.HLOCAL))


def secret(role, create=False):
    if role not in (ADMIN, 'ai_sqg_app', 'ai_sqg_test_client'):
        raise ValueError('Unknown local DEV secret')
    path = SECRET / (role + '.dpapi')
    if not path.exists():
        if not create:
            raise RuntimeError('No local DPAPI secret exists')
        value = secrets.token_urlsafe(48).encode('ascii')
        path.write_bytes(dpapi(value))
        return value.decode('ascii')
    return dpapi(path.read_bytes(), decrypt=True).decode('utf-8')


def connection_profile(create=False):
    path = SECRET / 'connection-profile.dpapi'
    if not path.exists():
        if not create:
            raise RuntimeError('No protected local DEV connection profile exists')
        profile = {'schemaVersion':'1.0', 'host':'127.0.0.1', 'port':'5432',
            'maintenanceDatabase':'postgres', 'applicationDatabase':'ai_sqg_dev', 'applicationRole':'ai_sqg_app'}
        path.write_bytes(dpapi(json.dumps(profile).encode('utf-8')))
    profile = json.loads(dpapi(path.read_bytes(), decrypt=True))
    if profile.get('host') != '127.0.0.1' or str(profile.get('port')) != '5432':
        raise RuntimeError('This M0 tool is restricted to the authorized local DEV endpoint')
    return profile


def current_sid():
    command = '[Security.Principal.WindowsIdentity]::GetCurrent().User.Value'
    return subprocess.run(['powershell.exe', '-NoProfile', '-Command', command], check=True, capture_output=True, text=True).stdout.strip()


def password_pipe(password):
    """Return a one-client pipe; verify initdb's PID before sending any secret."""
    kernel = C.WinDLL('kernel32', use_last_error=True)
    advapi = C.WinDLL('advapi32', use_last_error=True)
    kernel.CreateNamedPipeW.restype = W.HANDLE
    kernel.CreateNamedPipeW.argtypes = [W.LPCWSTR, W.DWORD, W.DWORD, W.DWORD, W.DWORD, W.DWORD, W.DWORD, C.c_void_p]
    for name in ('ConnectNamedPipe', 'DisconnectNamedPipe', 'CloseHandle', 'FlushFileBuffers'):
        getattr(kernel, name).argtypes = [W.HANDLE] + ([C.c_void_p] if name == 'ConnectNamedPipe' else [])
    kernel.WriteFile.argtypes = [W.HANDLE, C.c_void_p, W.DWORD, C.POINTER(W.DWORD), C.c_void_p]
    kernel.GetNamedPipeClientProcessId.argtypes = [W.HANDLE, C.POINTER(W.ULONG)]
    kernel.LocalFree.argtypes = [W.HLOCAL]
    class SecurityAttributes(C.Structure):
        _fields_ = [('length', W.DWORD), ('descriptor', C.c_void_p), ('inherit', W.BOOL)]
    descriptor = C.c_void_p()
    sddl = 'D:P(A;;GA;;;' + current_sid() + ')(A;;GA;;;SY)'
    if not advapi.ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, C.byref(descriptor), None):
        raise OSError('Cannot protect the local initialization pipe')
    attributes = SecurityAttributes(C.sizeof(SecurityAttributes), descriptor, False)
    name = '\\\\.\\pipe\\ai-sqg-initdb-' + uuid.uuid4().hex
    handle = kernel.CreateNamedPipeW(name, 2, 8, 1, 4096, 4096, 10000, C.byref(attributes))
    kernel.LocalFree(descriptor)
    if handle == C.c_void_p(-1).value:
        raise OSError('Cannot create local initialization pipe')
    ready = threading.Event()
    state = {}
    def send():
        try:
            if not kernel.ConnectNamedPipe(handle, None) and C.get_last_error() != 535:
                raise OSError('Pipe connection failed')
            if not ready.wait(15):
                raise OSError('Initialization process was not identified')
            pid = W.ULONG()
            if not kernel.GetNamedPipeClientProcessId(handle, C.byref(pid)):
                raise OSError('Unidentified pipe client; secret was not sent')
            # On Windows initdb relaunches itself with a restricted token. Accept only
            # that exact executable and a short, verified chain to our launched PID.
            ancestor = pid.value
            for _ in range(3):
                if ancestor == state['pid']:
                    break
                command = ('$p=Get-CimInstance Win32_Process -Filter "ProcessId=' + str(ancestor) +
                    '"; @{parent=$p.ParentProcessId;image=$p.ExecutablePath}|ConvertTo-Json -Compress')
                info = json.loads(subprocess.run(['powershell.exe', '-NoProfile', '-Command', command],
                    check=True, capture_output=True, text=True).stdout)
                if not info.get('image') or Path(info['image']).resolve() != (BIN / 'initdb.exe').resolve():
                    raise OSError('Unexpected initialization executable; secret was not sent')
                ancestor = info['parent']
            if ancestor != state['pid']:
                raise OSError('Unexpected pipe ancestry; secret was not sent')
            payload = C.create_string_buffer((password + '\n').encode('utf-8'))
            written = W.DWORD()
            if not kernel.WriteFile(handle, payload, len(payload.raw) - 1, C.byref(written), None):
                raise OSError('Cannot transfer initialization secret')
            kernel.FlushFileBuffers(handle)
            C.memset(payload, 0, C.sizeof(payload))
        except Exception as ex:
            state['error'] = str(ex)
        finally:
            kernel.DisconnectNamedPipe(handle)
            kernel.CloseHandle(handle)
    thread = threading.Thread(target=send, daemon=True)
    thread.start()
    return name, state, ready, thread


def initialize():
    data = DEV / 'data'
    if data.exists():
        raise RuntimeError('Refusing to overwrite an existing PostgreSQL data directory')
    if not SECRET.is_dir():
        raise RuntimeError('Create the ACL-protected secret directory first')
    DEV.mkdir(parents=True, exist_ok=True)
    connection_profile(create=True)
    name, state, ready, thread = password_pipe(secret(ADMIN, create=True))
    process = subprocess.Popen([str(BIN / 'initdb.exe'), '-D', str(data), '-U', ADMIN,
        '--encoding=UTF8', '--locale=C', '--auth=scram-sha-256', '--pwfile=' + name],
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
    state['pid'] = process.pid
    ready.set()
    stdout, stderr = process.communicate(timeout=120)
    thread.join(timeout=10)
    if process.returncode or state.get('error'):
        raise RuntimeError('initdb failed: ' + state.get('error', stderr.decode('utf-8', errors='replace')))
    config = """\n# AI-SQG DEV ONLY: initialized by the explicitly authorized M0 task.
cluster_name = 'AI-SQG DEV'
listen_addresses = '127.0.0.1'
port = 5432
password_encryption = 'scram-sha-256'
logging_collector = on
log_directory = 'log'
log_filename = 'ai-sqg-%Y-%m-%d.log'
log_statement = 'none'
log_min_error_statement = 'panic'
log_error_verbosity = 'terse'
log_connections = off
log_disconnections = off
"""
    with (data / 'postgresql.conf').open('a', encoding='utf-8') as stream:
        stream.write(config)
    (data / 'pg_hba.conf').write_text('host all all 127.0.0.1/32 scram-sha-256\n', encoding='ascii')
    (DEV / 'initialization.json').write_text(json.dumps({'initialized': True, 'version': '18',
        'listenAddress': '127.0.0.1', 'port': 5432, 'authentication': 'scram-sha-256',
        'secretProtection': 'Windows DPAPI CurrentUser + restricted ACL; no plaintext password file'}, indent=2) + '\n')
    print('Initialized AI-SQG-only cluster with SCRAM and DPAPI-protected random credentials.')


class DbError(RuntimeError):
    def __init__(self, state, message):
        self.state = state
        super().__init__(state + ': ' + message)


class Connection:
    def __init__(self, database='postgres', role=ADMIN, password_override=None):
        self.dll_directory = os.add_dll_directory(str(BIN))
        self.lib = C.CDLL(str(BIN / 'libpq.dll'))
        for name, restype, args in (
            ('PQconnectdbParams', C.c_void_p, [C.POINTER(C.c_char_p), C.POINTER(C.c_char_p), C.c_int]),
            ('PQstatus', C.c_int, [C.c_void_p]), ('PQfinish', None, [C.c_void_p]),
            ('PQexec', C.c_void_p, [C.c_void_p, C.c_char_p]), ('PQresultStatus', C.c_int, [C.c_void_p]),
            ('PQntuples', C.c_int, [C.c_void_p]), ('PQnfields', C.c_int, [C.c_void_p]),
            ('PQgetvalue', C.c_char_p, [C.c_void_p, C.c_int, C.c_int]), ('PQclear', None, [C.c_void_p]),
            ('PQresultErrorField', C.c_char_p, [C.c_void_p, C.c_int]),
            ('PQencryptPasswordConn', C.c_void_p, [C.c_void_p, C.c_char_p, C.c_char_p, C.c_char_p]),
            ('PQfreemem', None, [C.c_void_p])):
            f = getattr(self.lib, name); f.restype = restype; f.argtypes = args
        profile = connection_profile()
        parameters = {'host': profile['host'], 'port': str(profile['port']), 'dbname': database, 'user': role,
            'password': secret(role) if password_override is None else password_override,
            'connect_timeout': '8', 'application_name': 'AI-SQG-M0-DEV-validation'}
        keys = (C.c_char_p * (len(parameters) + 1))(*[k.encode() for k in parameters])
        values = (C.c_char_p * (len(parameters) + 1))(*[v.encode() for v in parameters.values()])
        self.handle = self.lib.PQconnectdbParams(keys, values, 0)
        if self.lib.PQstatus(self.handle) != 0:
            self.close()
            raise RuntimeError('Local DEV connection failed; credentials were not logged')
    def sql(self, sql, sensitive=False):
        result = self.lib.PQexec(self.handle, sql.encode('utf-8'))
        try:
            status = self.lib.PQresultStatus(result)
            if status not in (1, 2):
                code = self.lib.PQresultErrorField(result, ord('C')) or b'UNKNOWN'
                primary = self.lib.PQresultErrorField(result, ord('M')) or b'Database error'
                raise DbError(code.decode(), 'Sensitive operation failed' if sensitive else primary.decode('utf-8', errors='replace'))
            return [[self.lib.PQgetvalue(result, i, j).decode('utf-8') for j in range(self.lib.PQnfields(result))]
                for i in range(self.lib.PQntuples(result))]
        finally:
            self.lib.PQclear(result)
    def create_login(self, role):
        password = secret(role, create=True).encode()
        pointer = self.lib.PQencryptPasswordConn(self.handle, password, role.encode(), b'scram-sha-256')
        if not pointer:
            raise RuntimeError('Cannot generate SCRAM verifier')
        try:
            verifier = C.string_at(pointer).decode('ascii')
            self.sql('CREATE ROLE ' + role + " LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '" + verifier + "'", sensitive=True)
        finally:
            self.lib.PQfreemem(pointer)
    def close(self):
        if getattr(self, 'handle', None):
            self.lib.PQfinish(self.handle); self.handle = None
            self.dll_directory.close()
    def __enter__(self):
        return self
    def __exit__(self, *args):
        self.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('operation', choices=['initialize'])
    args = parser.parse_args()
    initialize()
