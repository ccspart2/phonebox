"""Set up (or remove) the Claude Code status line that gives the AI sessions widget each chat's context use.

    python3 tools/install-claude-context.py [--uninstall] [--force] [CONFIG_DIR ...]

CONFIG_DIR is a Claude Code folder (CLAUDE_CONFIG_DIR); without one, ~/.claude. For each folder this copies
tools/claude-context-statusline.sh to <folder>/phonebox/statusline.sh and sets it as "statusLine" in
<folder>/settings.json (the first change keeps a copy as settings.json.before-phonebox-context). A status line of
your own is left alone unless --force. --uninstall takes the status line out again and deletes <folder>/phonebox.
Claude Code picks the change up in chats already open.
"""
import argparse, json, os, pathlib, shlex, shutil, sys, tempfile

SCRIPT = pathlib.Path(__file__).resolve().parent / 'claude-context-statusline.sh'
MARK = '/phonebox/statusline.sh'


def ours(status_line):
    return isinstance(status_line, dict) and MARK in str(status_line.get('command', ''))


def load(settings):
    if not settings.exists():
        return {}
    data = json.loads(settings.read_text(encoding='utf-8') or '{}')
    if not isinstance(data, dict):
        raise ValueError(f'{settings} is not a JSON object')
    return data


def save(settings, data):
    # written next to it and renamed into place, so Claude Code never reads half a file
    fd, tmp = tempfile.mkstemp(dir=settings.parent, prefix='.settings.', suffix='.json')
    with os.fdopen(fd, 'w', encoding='utf-8') as f:
        json.dump(data, f, indent=2, ensure_ascii=False)
        f.write('\n')
    if settings.exists():
        shutil.copymode(settings, tmp)
    os.replace(tmp, settings)


def install(folder, force):
    settings = folder / 'settings.json'
    data = load(settings)
    current = data.get('statusLine')
    if current and not ours(current) and not force:
        print(f'{folder}: skipped, it already has a status line of its own: {json.dumps(current)}  (--force replaces it)')
        return False
    target = folder / 'phonebox' / 'statusline.sh'
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(SCRIPT, target)
    target.chmod(0o755)
    backup = folder / 'settings.json.before-phonebox-context'
    if settings.exists() and not backup.exists():
        shutil.copy2(settings, backup)
    data['statusLine'] = {'type': 'command', 'command': 'sh ' + shlex.quote(str(target)), 'padding': 0}
    save(settings, data)
    print(f'{folder}: status line set ({target})')
    return True


def uninstall(folder):
    settings = folder / 'settings.json'
    data = load(settings)
    if ours(data.get('statusLine')):
        del data['statusLine']
        save(settings, data)
        print(f'{folder}: status line removed')
    elif data.get('statusLine'):
        print(f'{folder}: its status line is not PhoneBox\'s, left alone')
    shutil.rmtree(folder / 'phonebox', ignore_errors=True)
    return True


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument('folders', nargs='*', help='Claude Code config folders (default: ~/.claude)')
    parser.add_argument('--uninstall', action='store_true', help='take the status line out again')
    parser.add_argument('--force', action='store_true', help='replace a status line of your own')
    args = parser.parse_args()
    ok = True
    for name in args.folders or ['~/.claude']:
        folder = pathlib.Path(name).expanduser().resolve()
        if not folder.is_dir():
            print(f'{folder}: no such folder'); ok = False; continue
        try:
            ok &= uninstall(folder) if args.uninstall else install(folder, args.force)
        except (OSError, ValueError) as e:
            print(f'{folder}: {e}'); ok = False
    return 0 if ok else 1


if __name__ == '__main__':
    sys.exit(main())
