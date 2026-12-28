"""Allow the short Windows CI path only for known documentation edits."""
import json
import os
from pathlib import Path
import re
import subprocess


DOCUMENTS = {
    'AGENTS.md', 'ARCHITECTURE.md', 'CONTRIBUTING.md', 'DESIGN-SYSTEM.md',
    'DEVELOPMENT.md', 'README.md', 'README_EN.md', 'TESTING.md', 'USAGE.md',
    'docs/adr/README.md', 'docs/screenshots/README.md',
    '.github/pull_request_template.md', '.github/ISSUE_TEMPLATE/bug_report.md',
    '.github/ISSUE_TEMPLATE/feature_request.md',
}


def only_edits(raw):
    # NUL separators preserve unusual filenames. With renames disabled every
    # record is one header and one path. Only edits of regular files qualify.
    fields = raw.split(b'\0')
    if fields.pop() or not fields or len(fields) % 2:
        return False
    for header, name in zip(fields[::2], fields[1::2]):
        if not re.fullmatch(rb':100644 100644 [0-9a-f]{40} [0-9a-f]{40} M', header):
            return False
        path = name.decode('utf-8')
        if path not in DOCUMENTS and not re.fullmatch(r'docs/adr/[0-9]{4}-[a-z0-9-]+\.md', path):
            return False
    return True


def git(*args):
    return subprocess.check_output(['git', '--no-replace-objects', *args],
                                   stderr=subprocess.DEVNULL, timeout=30)


def docs_only(event, payload, sha):
    if event == 'pull_request':
        pr = payload['pull_request']
        base = pr['base']['sha']
        if pr['base']['ref'] != 'main':
            return False
        # Check the actual Actions merge tree against its base, including
        # code pushed earlier in the PR, not just the latest commit.
        parents = git('show', '-s', '--format=%P', 'HEAD').decode().split()
        if parents != [base, pr['head']['sha']]:
            return False
    elif event == 'push':
        base = payload['before']
        if payload['ref'] != 'refs/heads/main' or payload['after'] != sha or payload['forced']:
            return False
    else:
        return False
    if not re.fullmatch('[0-9a-f]{40}', base) or base == '0' * 40:
        return False
    if git('rev-parse', 'HEAD').decode().strip() != sha:
        return False
    git('merge-base', '--is-ancestor', base, 'HEAD')
    return only_edits(git('diff', '--raw', '--no-abbrev', '-z', '--no-renames',
                          '--no-ext-diff', '--no-textconv', '--ignore-submodules=none', base, 'HEAD', '--'))


def classify():
    try:
        payload = json.loads(Path(os.environ['GITHUB_EVENT_PATH']).read_text(encoding='utf-8'))
        return docs_only(os.environ['GITHUB_EVENT_NAME'], payload, os.environ['GITHUB_SHA'])
    except (OSError, KeyError, TypeError, ValueError, subprocess.SubprocessError):
        print('Unable to verify the complete change. Running full checks.')
        return False


if __name__ == '__main__':
    short = classify()
    print('Documentation only. Checking history, assets and source archive.' if short else 'Full Windows checks.')
    with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as output:
        print('docs_only=' + str(short).lower(), file=output)
