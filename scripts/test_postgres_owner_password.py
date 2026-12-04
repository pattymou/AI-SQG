"""Offline tests: synthetic credentials only; never connect to any database."""
import ctypes as C
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('owner_password', Path(__file__).with_name('postgres-owner-password.py'))
owner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(owner)


class OwnerPasswordTests(unittest.TestCase):
    def test_confirmation_without_minimum_length(self):
        self.assertTrue(owner.valid_password('synthetic-password-A', 'synthetic-password-A'))
        self.assertTrue(owner.valid_password('short', 'short'))
        self.assertTrue(owner.valid_password('x', 'x'))
        self.assertFalse(owner.valid_password('synthetic-password-A', 'synthetic-password-B'))

    def test_control_characters_rejected(self):
        for control in ('\x00', '\n', '\r'):
            value = 'synthetic-password' + control
            self.assertFalse(owner.valid_password(value, value))

    def test_unicode_supported(self):
        self.assertTrue(owner.valid_password('合成測試密碼' * 4, '合成測試密碼' * 4))

    def scenario(self, commit_error=False):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        paths = {name: root / name for name in ('TARGET','OLD','PENDING','LOCK')}
        paths['SECRET'] = root
        paths['TARGET'].write_bytes(b'encrypted:synthetic-old-password')
        statements = []
        verifier = C.create_string_buffer(b'SCRAM-SHA-256$synthetic-verifier')

        class FakeLib:
            def PQencryptPasswordConn(self, *args):
                return C.addressof(verifier)

            def PQfreemem(self, pointer):
                pass

        class FakeConnection:
            def __init__(self, password_override=None):
                if password_override is not None and password_override != 'synthetic-old-password':
                    raise RuntimeError('Synthetic authentication failed')
                self.handle = 1
                self.lib = FakeLib()

            def sql(self, sql, sensitive=False):
                statements.append(sql)
                if sql == 'COMMIT' and commit_error:
                    raise RuntimeError('Synthetic COMMIT failure')

            def close(self):
                pass

            def __enter__(self):
                return self

            def __exit__(self, *args):
                pass

        def fake_dpapi(data, decrypt=False):
            return data.removeprefix(b'encrypted:') if decrypt else b'encrypted:' + data

        patches = patch.multiple(owner, **paths, Connection=FakeConnection, dpapi=fake_dpapi)
        patches.start()
        self.addCleanup(patches.stop)
        return paths, statements

    def test_success_updates_ciphertext_and_removes_recovery(self):
        paths, statements = self.scenario()
        with patch.object(owner, 'audit', return_value={}), patch.object(owner, 'status') as status:
            owner.rotate('synthetic-new-password')
        self.assertEqual(paths['TARGET'].read_bytes(), b'encrypted:synthetic-new-password')
        self.assertFalse(paths['OLD'].exists())
        self.assertFalse(paths['LOCK'].exists())
        status.assert_called_once_with('completed', ownerSubmitted=True)
        self.assertIn('COMMIT', statements)
        self.assertNotIn('synthetic-new-password', ' '.join(statements))

    def test_failed_commit_restores_matching_controlled_secret(self):
        paths, statements = self.scenario(commit_error=True)
        with patch.object(owner, 'audit', return_value={}), patch.object(owner, 'status') as status:
            with self.assertRaises(RuntimeError):
                owner.rotate('synthetic-new-password')
        self.assertEqual(paths['TARGET'].read_bytes(), b'encrypted:synthetic-old-password')
        self.assertTrue(paths['OLD'].exists())
        self.assertFalse(paths['LOCK'].exists())
        self.assertIn('ROLLBACK', statements)
        self.assertEqual(sum(s.startswith('ALTER ROLE') for s in statements), 1)
        status.assert_called_once_with('verification-incomplete', ownerSubmitted=True, controlledLoginRecovered=True)

    def test_unresolved_recovery_blocks_new_change(self):
        paths, statements = self.scenario()
        paths['OLD'].write_bytes(b'encrypted:synthetic-old-password')
        with self.assertRaises(RuntimeError):
            owner.rotate('synthetic-new-password')
        self.assertEqual(statements, [])
        self.assertFalse(paths['LOCK'].exists())


if __name__ == '__main__':
    unittest.main()
