"""Exercise CI routing locally, without changing the checkout or contacting GitHub."""
from contextlib import chdir
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch


spec = importlib.util.spec_from_file_location('scope', Path(__file__).resolve().parents[1] / 'build/WindowsScope.py')
scope = importlib.util.module_from_spec(spec)
spec.loader.exec_module(scope)


def edit(name):
    return b':100644 100644 ' + b'a' * 40 + b' ' + b'b' * 40 + b' M\0' + name + b'\0'


class ScopeChecks(unittest.TestCase):
    def test_allowed_paths(self):
        self.assertTrue(scope.only_edits(edit(b'README.md') + edit(b'docs/adr/0012-module-permissions.md')))
        self.assertTrue(scope.only_edits(edit(b'AGENTS.md') + edit(b'.github/pull_request_template.md')))

    def test_no_skips_for_mixed_or_sensitive_changes(self):
        for path in (b'src/App.xaml.cs', b'tests/Test.py', b'.github/workflows/windows.yml',
                     b'LICENSE-AUDIT.md', b'THIRD-PARTY.md', b'docs/RELEASE.md', b'CHANGELOG.md',
                     b'build/database/README.md', b'packaging/README.md', b'docs/screenshots/home-dark.png',
                     b'README.MD', b'README.md\nsrc/file.cs', b'unknown.md'):
            with self.subTest(path=path):
                self.assertFalse(scope.only_edits(edit(b'README.md') * 301 + edit(path)))

    def test_unexpected_diff(self):
        doc = edit(b'README.md')
        for raw in (b'', doc[:-1], doc + b'extra\0', doc.replace(b' M\0', b' D\0'),
                    doc.replace(b'100644 100644', b'100644 100755')):
            self.assertFalse(scope.only_edits(raw))

    def test_unverified_events(self):
        self.assertFalse(scope.docs_only('workflow_dispatch', {}, 'unused'))
        with tempfile.TemporaryDirectory() as folder:
            event = Path(folder) / 'event.json'
            # Keep simulated failures out of the real workflow's routing log.
            with patch('builtins.print'), patch.dict(os.environ, GITHUB_EVENT_PATH=str(event),
                                                     GITHUB_EVENT_NAME='push', GITHUB_SHA='a' * 40):
                self.assertFalse(scope.classify())
                event.write_text(json.dumps({'ref': 'refs/heads/main', 'before': 'b' * 40,
                                             'after': 'a' * 40, 'forced': False}), encoding='utf-8')
                with patch.object(scope, 'git', side_effect=subprocess.CalledProcessError(1, 'git')):
                    self.assertFalse(scope.classify())

    def test_git_ranges(self):
        # Make actual two-parent PR trees. All objects live in the temporary repo.
        with tempfile.TemporaryDirectory() as folder, chdir(folder):
            git = scope.git
            git('init', '-q', '-b', 'main')

            def commit(*parents):
                git('add', '-A')
                tree = git('write-tree').decode().strip()
                links = [arg for parent in parents for arg in ('-p', parent)]
                return git('-c', 'user.name=fixture', '-c', 'user.email=fixture@users.noreply.github.com',
                           'commit-tree', tree, *links, '-m', 'fixture').decode().strip()

            def check(base, head, expected):
                merge = commit(base, head)
                git('update-ref', 'HEAD', merge)
                pr = {'pull_request': {'base': {'ref': 'main', 'sha': base}, 'head': {'sha': head}}}
                push = {'ref': 'refs/heads/main', 'before': base, 'after': merge, 'forced': False}
                self.assertEqual(scope.docs_only('pull_request', pr, merge), expected)
                self.assertEqual(scope.docs_only('push', push, merge), expected)
                self.assertFalse(scope.docs_only('push', dict(push, forced=True), merge))
                self.assertFalse(scope.docs_only('push', dict(push, before='0' * 40), merge))
                self.assertFalse(scope.docs_only('pull_request', pr, head))
                pr['pull_request']['head']['sha'] = base
                self.assertFalse(scope.docs_only('pull_request', pr, merge))

            Path('README.md').write_text('original')
            Path('file.cs').write_text('original code')
            base = commit()
            Path('README.md').write_text('new documentation')
            check(base, commit(base), True)
            Path('file.cs').write_text('new code')
            code = commit(base)
            Path('README.md').write_text('last commit only changes a document')
            check(base, commit(code), False)
            Path('file.cs').rename('AGENTS.md')
            check(code, commit(code), False)


if __name__ == '__main__':
    unittest.main()
