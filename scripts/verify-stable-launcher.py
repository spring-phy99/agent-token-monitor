"""Check actual apphost forwarding without model calls or reading user logs."""
import argparse
import json
import pathlib
import shutil
import subprocess
import uuid

ROOT = pathlib.Path(__file__).resolve().parents[1]


def execute(exe, args, expected=0):
    result = subprocess.run([str(exe), *args], capture_output=True, timeout=45, creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode != expected:
        raise RuntimeError(f'Launcher exit {result.returncode}, expected {expected}: ' + result.stderr.decode(errors='replace'))
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--entry', type=pathlib.Path, required=True)
    parser.add_argument('--version', default='0.8.1')
    args = parser.parse_args()
    exe = args.entry.resolve()
    info = json.loads(execute(exe, ['--launcher-info']).stdout)
    assert pathlib.Path(info['executable']).parent.name == 'preview-' + args.version
    assert pathlib.Path(info['data']) == ROOT / 'artifacts/preview/data'
    assert execute(exe, ['--version']).stdout.strip() == ('CodexTokenMonitor ' + args.version).encode()
    assert execute(exe, ['--invalid-option'], 2).stderr.startswith(b'Usage:')
    area = ROOT / 'artifacts/tests' / ('stable-launcher-' + uuid.uuid4().hex)
    home, data = area / 'home with spaces', area / 'data with spaces'
    (home / 'sessions').mkdir(parents=True)
    report = area / 'result with spaces.json'
    execute(exe, ['--collect', '--codex-home', str(home), '--data-dir', str(data), '--report', str(report)])
    value = json.loads(report.read_text(encoding='utf-8-sig'))
    assert value['Files'] == value['Records'] == 0 and (data / 'usage.sqlite').exists()
    # A malformed or recursive release manifest must fail before starting another process.
    fake = area / 'fake-root'
    target = fake / 'artifacts/launcher'
    target.mkdir(parents=True)
    (fake / 'CodexTokenMonitor.slnx').write_text('<Solution/>', encoding='utf-8')
    for source in exe.parent.glob('CodexTokenMonitor.Launcher.*'):
        if source.suffix in ('.dll', '.json'):
            shutil.copy2(source, target / source.name)
    shutil.copy2(exe, target / 'CodexTokenMonitor.exe')
    manifest = fake / 'artifacts/current-release.json'
    manifest.write_text(json.dumps(dict(executable=str(ROOT / ('artifacts/preview-' + args.version) / 'CodexTokenMonitor.exe'))), encoding='utf-8')
    execute(target / 'CodexTokenMonitor.exe', ['--launcher-info'], 1)
    (target / 'CodexTokenMonitor.dll').write_bytes(b'not loaded')
    manifest.write_text(json.dumps(dict(executable='artifacts/launcher/CodexTokenMonitor.exe')), encoding='utf-8')
    execute(target / 'CodexTokenMonitor.exe', ['--version'], 1)
    result = dict(status='passed', entry=str(exe), actual_target=info['executable'], canonical_data=info['data'],
                  version_stdout_forwarded=True, invalid_exit_forwarded=True, quoted_paths_preserved=True,
                  absolute_target_rejected=True, recursive_target_rejected=True, original_logs_written=False)
    output = ROOT / 'artifacts/verification/startup-fix' / ('launcher-' + exe.parent.name + '.json')
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
