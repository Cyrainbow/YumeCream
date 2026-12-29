"""Check commit messages and artwork without changing the project history or config."""
from contextlib import chdir
import os
from pathlib import Path
import importlib.util
import tempfile
import unittest
from unittest.mock import patch


spec = importlib.util.spec_from_file_location('guard', Path(__file__).resolve().parents[1] / 'build/SourceGuard.py')
guard = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guard)
PRIVATE = b'contributor' + b'@example.org'
PUBLIC = b'42+contributor@users.noreply.github.com'


class PrivacyChecks(unittest.TestCase):
    def test_contributor_and_merge_identity_are_not_restricted(self):
        with tempfile.TemporaryDirectory() as tmp, chdir(tmp), patch.dict(os.environ, {
            'GIT_AUTHOR_NAME': 'Contributor', 'GIT_AUTHOR_EMAIL': PRIVATE.decode(),
            'GIT_COMMITTER_NAME': 'Maintainer', 'GIT_COMMITTER_EMAIL': 'maintainer@example.org',
        }):
            guard.git('init', '-q')
            tree = guard.git('write-tree').decode().strip()

            def commit(message, *parents):
                links = [arg for parent in parents for arg in ('-p', parent)]
                return guard.git('commit-tree', tree, *links, '-m', message).decode().strip()

            base = commit('Base')
            head = commit('Change', base)
            os.environ['GIT_COMMITTER_EMAIL'] = 'noreply@github.com'
            guard.check_commits(commit('Merge', base, head))
            bad = commit('Contact ' + PRIVATE.decode(), base)
            with self.assertRaises(SystemExit) as error:
                guard.check_commits(commit('Merge', base, bad))
            self.assertNotIn(PRIVATE.decode(), str(error.exception))

    def verify(self, message=b'Build test'):
        entry = b'\0'.join([b'0' * 40, message, b''])
        with patch.object(guard, 'git', return_value=entry):
            guard.check_commits('HEAD')

    def test_public_trailer(self):
        self.verify()
        self.verify(message=b'Co-authored-by: Example <' + PUBLIC + b'>')

    def test_secret_headers_and_urls(self):
        for kind in (b'ENCRYPTED PRIVATE KEY', b'DSA PRIVATE KEY', b'PGP PRIVATE KEY BLOCK'):
            with self.assertRaises(SystemExit):
                self.verify(message=b'-----BEGIN ' + kind + b'-----')
        for scheme in (b'http', b'https'):
            with self.assertRaises(SystemExit):
                self.verify(message=scheme + b'://user:sample@example.invalid')
        self.verify(message=b'https://example.invalid:443/path')

    def test_reject_without_logging_personal_info(self):
        for item in [dict(message=b'Co-authored-by: Example <' + PRIVATE + b'>'),
                     dict(message=b'ghp' + b'_' + b'A' * 36),
                     dict(message=b'/'.join([b'C:', b'Users', b'Example', b'project']))]:
            with self.assertRaises(SystemExit) as error:
                self.verify(**item)
            self.assertNotIn(PRIVATE.decode(), str(error.exception))


class ArtworkChecks(unittest.TestCase):
    def test_original_and_reviewed_artwork(self):
        old = 'src/Art/YumeCream-A4.png'
        pdf = 'licenses/MiSans-Agreement.pdf'
        ico = 'src/Art/YumeCream.ico'
        home = 'docs/empty-library.png'
        base = {old: 'original', ico: 'previous', home: 'screenshot', pdf: 'agreement'}
        new = {**guard.CLOUD_ART, pdf: base[pdf]}
        guard.check_artwork(base, base)
        guard.check_artwork(new, base)
        for invalid in [{**new, old: base[old]}, {**new, ico: base[ico]},
                        {**base, ico: new[ico]}, {**new, home: new[ico]},
                        {k: v for k, v in new.items() if k != home},
                        *({**new, path: 'modified'} for path in new)]:
            with self.subTest(inventory=invalid), self.assertRaises(SystemExit):
                guard.check_artwork(invalid, base)


if __name__ == '__main__':
    unittest.main()
