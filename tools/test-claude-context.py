"""Tests for tools/claude-context-statusline.sh and tools/install-claude-context.py, in a temporary folder."""
import json, os, pathlib, subprocess, sys, tempfile, time

TOOLS = pathlib.Path(__file__).resolve().parent
INSTALL = TOOLS / 'install-claude-context.py'

REPLY = {
    'session_id': '0b6c1f9e-1111-4a2b-9c3d-123456789abc',
    'model': {'id': 'claude-test', 'display_name': 'Test'},
    'context_window': {'context_window_size': 200000, 'used_percentage': 42.4,
                       'current_usage': {'input_tokens': 12, 'cache_creation_input_tokens': 1500, 'cache_read_input_tokens': 82488}},
    'rate_limits': {'five_hour': {'used_percentage': 7}},
}


def run(*args, stdin=None):
    return subprocess.run(args, input=stdin, capture_output=True, text=True, check=False)


def install(*args):
    return run(sys.executable, '-I', str(INSTALL), *args)


with tempfile.TemporaryDirectory() as tmp:
    home = pathlib.Path(tmp)
    work = home / '.claude-work'
    work.mkdir()
    (work / 'settings.json').write_text(json.dumps({'model': 'opus', 'hooks': {}}, indent=2))

    # install: the script is copied, the status line set, the other settings kept, a backup made
    r = install(str(work))
    assert r.returncode == 0, r.stdout + r.stderr
    settings = json.loads((work / 'settings.json').read_text())
    script = work / 'phonebox' / 'statusline.sh'
    assert settings['model'] == 'opus' and settings['hooks'] == {}, settings
    assert settings['statusLine']['type'] == 'command' and str(script) in settings['statusLine']['command'], settings
    assert os.access(script, os.X_OK)
    assert json.loads((work / 'settings.json.before-phonebox-context').read_text()) == {'model': 'opus', 'hooks': {}}

    # the status line as Claude Code runs it: the reply saved under the chat's id, nothing printed
    r = run('sh', '-c', settings['statusLine']['command'], stdin=json.dumps(REPLY))
    assert r.returncode == 0 and r.stdout == '', (r.returncode, r.stdout, r.stderr)
    saved = work / 'phonebox' / 'context' / (REPLY['session_id'] + '.json')
    assert json.loads(saved.read_text())['context_window']['used_percentage'] == 42.4
    assert [p.name for p in saved.parent.iterdir()] == [saved.name], list(saved.parent.iterdir())  # no temp file left

    # pretty-printed JSON works too; an id that is not a plain name is not written anywhere
    r = run('sh', str(script), stdin=json.dumps(dict(REPLY, session_id='2f00aaaa-2222'), indent=2))
    assert r.returncode == 0 and (saved.parent / '2f00aaaa-2222.json').exists()
    r = run('sh', str(script), stdin=json.dumps(dict(REPLY, session_id='../../evil')))
    assert r.returncode == 0 and not (work / 'evil.json').exists() and not (home / 'evil.json').exists()
    r = run('sh', str(script), stdin='')
    assert r.returncode == 0

    # a new chat clears files nobody updated for a week, and keeps the rest
    old = saved.parent / 'dead-0000.json'
    old.write_text('{}')
    week_ago = time.time() - 8 * 86400
    os.utime(old, (week_ago, week_ago))
    run('sh', str(script), stdin=json.dumps(dict(REPLY, session_id='3e00bbbb-3333')))
    assert not old.exists() and saved.exists()

    # a status line of the user's own is left alone, unless --force
    mine = home / '.claude-mine'
    mine.mkdir()
    (mine / 'settings.json').write_text(json.dumps({'statusLine': {'type': 'command', 'command': 'my-line'}}))
    r = install(str(mine))
    assert r.returncode == 1 and 'skipped' in r.stdout, r.stdout
    assert json.loads((mine / 'settings.json').read_text())['statusLine']['command'] == 'my-line'
    r = install('--uninstall', str(mine))
    assert json.loads((mine / 'settings.json').read_text())['statusLine']['command'] == 'my-line'

    # installing again changes nothing; a folder without settings.json gets one
    assert install(str(work)).returncode == 0
    assert json.loads((work / 'settings.json').read_text()) == settings
    fresh = home / '.claude-fresh'
    fresh.mkdir()
    assert install(str(fresh)).returncode == 0 and 'statusLine' in json.loads((fresh / 'settings.json').read_text())

    # uninstall: the status line and the saved files go, the rest of the settings stay
    r = install('--uninstall', str(work))
    assert r.returncode == 0, r.stdout
    assert json.loads((work / 'settings.json').read_text()) == {'model': 'opus', 'hooks': {}}
    assert not (work / 'phonebox').exists()

print('claude context status line: all checks passed')
