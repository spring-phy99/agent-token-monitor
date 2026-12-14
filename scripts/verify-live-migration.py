"""Snapshot the local ledger before deployment; verify retained rows afterwards."""
import argparse
import datetime
import hashlib
import json
import pathlib
import sqlite3

ROOT = pathlib.Path(__file__).resolve().parents[1]
DATA = ROOT / 'artifacts/preview/data'
COLUMNS = ['id', 'thread_id', 'parent_id', 'agent', 'at_ms', 'model', 'project',
           'input', 'cached', 'output', 'reasoning', 'evidence']


def digest(rows):
    result = hashlib.sha256()
    for row in rows:
        result.update(json.dumps(row, ensure_ascii=False, separators=(',', ':')).encode())
    return result.hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('mode', choices=['before', 'after'])
    parser.add_argument('--label', choices=['live-capture', 'history-speed', 'startup-fix'], default='live-capture')
    args = parser.parse_args()
    report_path = ROOT / 'artifacts/verification' / (args.label + '-before.json')
    connection = sqlite3.connect((DATA / 'usage.sqlite').as_uri() + '?mode=ro', uri=True)
    if args.mode == 'before':
        stamp = datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ')
        destination = ROOT / 'artifacts/backups' / ('before-' + args.label + '-' + stamp)
        destination.mkdir(parents=True, exist_ok=False)
        backup_path = destination / 'usage.sqlite'
        with sqlite3.connect(backup_path) as backup:
            connection.backup(backup)
        settings = json.loads((DATA / 'settings.json').read_text(encoding='utf-8-sig'))
        (destination / 'settings.json').write_text(json.dumps(settings, ensure_ascii=False, indent=2), encoding='utf-8')
        with sqlite3.connect(backup_path) as backup:
            count = backup.execute('SELECT count(*) FROM events').fetchone()[0]
            raw_hash = digest(backup.execute('SELECT ' + ','.join(COLUMNS) + ' FROM events ORDER BY id'))
            quick = backup.execute('PRAGMA quick_check').fetchone()[0]
            live_hash = digest(backup.execute('SELECT * FROM live_usage ORDER BY id'))
        report = dict(backup=str(backup_path), events=count, raw_events_sha256=raw_hash,
                      quick_check=quick, live_usage_sha256=live_hash, settings_backup=str(destination / 'settings.json'))
        report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    else:
        before = json.loads(report_path.read_text(encoding='utf-8'))
        connection.execute('ATTACH DATABASE ? AS original',
                           (pathlib.Path(before['backup']).as_uri() + '?mode=ro',))
        missing = connection.execute('SELECT count(*) FROM original.events b LEFT JOIN main.events a ON a.id=b.id WHERE a.id IS NULL').fetchone()[0]
        changed = connection.execute('SELECT count(*) FROM original.events b JOIN main.events a ON a.id=b.id WHERE ' +
                                     ' OR '.join('a.' + column + ' IS NOT b.' + column for column in COLUMNS)).fetchone()[0]
        retained_hash = digest(connection.execute('SELECT ' + ','.join('a.' + c for c in COLUMNS) +
                               ' FROM main.events a JOIN original.events b ON a.id=b.id ORDER BY a.id'))
        current_settings = json.loads((DATA / 'settings.json').read_text(encoding='utf-8-sig'))
        old_settings = json.loads(pathlib.Path(before['settings_backup']).read_text(encoding='utf-8'))
        settings_changed = [key for key, value in old_settings.items()
                            if key not in ('LiveCaptureEnabled', 'LiveCapturePort') and current_settings.get(key) != value]
        quick = connection.execute('PRAGMA quick_check').fetchone()[0]
        retained_live_hash = digest(connection.execute('SELECT a.* FROM main.live_usage a JOIN original.live_usage b ON a.id=b.id ORDER BY a.id'))
        live_preserved = 'live_usage_sha256' not in before or retained_live_hash == before['live_usage_sha256']
        report = dict(status='passed' if not missing and not changed and not settings_changed and quick == 'ok'
                      and retained_hash == before['raw_events_sha256'] and live_preserved else 'failed',
                      original_events=before['events'], current_events=connection.execute('SELECT count(*) FROM events').fetchone()[0],
                      missing_original_events=missing, changed_original_events=changed,
                      original_raw_sha256=before['raw_events_sha256'], retained_raw_sha256=retained_hash,
                      changed_existing_settings=settings_changed, quick_check=quick, live_usage_preserved=live_preserved,
                      live_rows=connection.execute('SELECT count(*) FROM live_usage').fetchone()[0], backup=before['backup'])
        (report_path.parent / (args.label + '-migration.json')).write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
        if report['status'] != 'passed':
            raise RuntimeError(json.dumps(report, ensure_ascii=False))
    print(json.dumps(report, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
