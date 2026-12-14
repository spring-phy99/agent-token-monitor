"""Recover validated v6 fingerprints overwritten by a legacy writer; never change events."""
import argparse
import collections
import hashlib
import json
import pathlib
import sqlite3

ROOT = pathlib.Path(__file__).resolve().parents[1]
DATA = ROOT / 'artifacts/preview/data/usage.sqlite'
REFERENCE = ROOT / 'artifacts/verification/history-speed/real-after-data/usage.sqlite'
OUT = ROOT / 'artifacts/verification/startup-fix'


def digest(rows):
    result = hashlib.sha256()
    for row in rows:
        result.update(json.dumps(row, ensure_ascii=False, separators=(',', ':')).encode())
    return result.hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    mode = 'rw' if args.apply else 'ro'
    db = sqlite3.connect(DATA.as_uri() + '?mode=' + mode, uri=True, timeout=15)
    db.execute('ATTACH DATABASE ? AS verified', (REFERENCE.as_uri() + '?mode=ro',))
    if args.apply:
        db.execute('BEGIN IMMEDIATE')
    before = digest(db.execute('SELECT * FROM main.events ORDER BY id'))
    references = {p: (f, d) for p, f, d in db.execute('SELECT path,fingerprint,diagnostics FROM verified.files')}
    eligible, skipped = [], collections.Counter()
    query = '''SELECT e.*,c.provider,c.chatgpt_account,c.agent_kind FROM {schema}.events e
        JOIN {schema}.file_events f ON f.event_id=e.id
        LEFT JOIN {schema}.accounting_context c ON c.thread_id=e.thread_id
        WHERE f.path=? ORDER BY e.id'''
    for path, old, diagnostic in db.execute('SELECT path,fingerprint,diagnostics FROM main.files').fetchall():
        if not old.startswith('history-5:'):
            continue
        reference = references.get(path)
        if not reference:
            skipped['no_verified_reference'] += 1
            continue
        mark, ref_diagnostic = reference
        a, b = old.split(':'), mark.split(':')
        if len(a) != 5 or len(b) != 6 or b[0] != 'history-6-accounting' or a[1:5] != b[1:5]:
            skipped['source_fingerprint_differs'] += 1
            continue
        source = pathlib.Path(path + ('.zst' if b[1] == 'True' else ''))
        try:
            stat = source.stat()
        except FileNotFoundError:
            skipped['source_missing'] += 1
            continue
        if stat.st_size != int(b[2]) or stat.st_mtime_ns // 100 + 621355968000000000 != int(b[3]):
            skipped['source_changed_since_verification'] += 1
            continue
        if json.loads(diagnostic) != json.loads(ref_diagnostic):
            skipped['diagnostics_differ'] += 1
            continue
        if db.execute(query.format(schema='main'), (path,)).fetchall() != db.execute(query.format(schema='verified'), (path,)).fetchall():
            skipped['events_or_accounting_context_differ'] += 1
            continue
        eligible.append((mark, path, old))
    if args.apply:
        db.executemany('UPDATE files SET fingerprint=? WHERE path=? AND fingerprint=?', eligible)
        after = digest(db.execute('SELECT * FROM main.events ORDER BY id'))
        if after != before:
            db.rollback()
            raise RuntimeError('Raw events unexpectedly changed; rolled back.')
        db.commit()
    report = dict(status='passed', applied=args.apply, repaired=len(eligible) if args.apply else 0,
                  eligible=len(eligible), skipped=dict(skipped), raw_events_sha256=before,
                  raw_events_modified=False, original_logs_written=False,
                  reference=str(REFERENCE), quick_check=db.execute('PRAGMA quick_check').fetchone()[0])
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / ('fingerprint-repair.json' if args.apply else 'fingerprint-repair-preview.json')).write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(report, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
