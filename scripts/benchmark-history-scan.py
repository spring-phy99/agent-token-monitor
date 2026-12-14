"""Compare old/new collectors on identical synthetic appends plus a copied real ledger."""
import hashlib
import json
import pathlib
import sqlite3
import statistics
import subprocess
import time

ROOT = pathlib.Path(__file__).resolve().parents[1]
AREA = ROOT / 'artifacts/verification/history-speed/controlled'
HOME = AREA / 'home'
SOURCE = HOME / 'sessions/active.jsonl'
SEED = ROOT / 'artifacts/verification/history-speed/baseline-data/usage.sqlite'


def record(value):
    return json.dumps(value, separators=(',', ':')).encode() + b'\n'


def usage(index):
    return record(dict(timestamp='2026-10-27T01:00:00Z', type='token_usage_record',
                       payload=dict(response_id='controlled-response-' + str(index), thread_id='controlled-owner', turn_id='controlled-turn',
                                    usage=dict(input_tokens=1000, cached_input_tokens=800, output_tokens=100, reasoning_output_tokens=20))))


FILLER = record(dict(type='response_item', payload=dict(type='message', content='synthetic non-accounting text ' * 2300)))


def collect(executable, data, report):
    started = time.perf_counter()
    result = subprocess.run([str(executable), '--collect', '--codex-home', str(HOME), '--data-dir', str(data), '--report', str(report)],
                            capture_output=True, timeout=120, creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode != 0:
        raise RuntimeError('Collector failed: ' + result.stderr.decode(errors='replace'))
    parsed = json.loads(report.read_text(encoding='utf-8-sig'))
    return dict(wall_ms=(time.perf_counter() - started) * 1000, collector_ms=parsed['Seconds'] * 1000,
                source_bytes=parsed.get('SourceBytesRead', SOURCE.stat().st_size if parsed['Updated'] else 0),
                incremental_files=parsed.get('IncrementalFiles', 0), records=parsed['Records'], updated=parsed['Updated'])


def main():
    SOURCE.parent.mkdir(parents=True, exist_ok=True)
    prefix = record(dict(timestamp='2026-10-27T00:00:00Z', type='session_meta', payload=dict(id='controlled-owner', cwd='D:\\controlled-history-benchmark')))
    prefix += record(dict(type='turn_context', payload=dict(model='gpt-6.1-sol', turn_id='controlled-turn')))
    implementations = [
        ('before', ROOT / 'artifacts/preview-0.6.8/CodexTokenMonitor.exe'),
        ('after', ROOT / 'src/CodexTokenMonitor/bin/Release/net10.0-windows/win-x64/CodexTokenMonitor.exe')]
    reports = {}
    digests = {}
    for label, exe in implementations:
        data = AREA / (label + '-data')
        if data.exists():
            raise RuntimeError('Controlled benchmark directory already exists; preserve prior evidence or choose a new directory.')
        data.mkdir(parents=True)
        with sqlite3.connect(SEED.as_uri() + '?mode=ro', uri=True) as a, sqlite3.connect(data / 'usage.sqlite') as b:
            a.backup(b)
        with SOURCE.open('wb') as stream:
            stream.write(prefix)
            for index in range(800):
                stream.write(FILLER)
                stream.write(usage(index))
        initialization = collect(exe, data, AREA / (label + '-initial.json'))
        appends, idle = [], []
        for iteration in range(3):
            with SOURCE.open('ab') as stream:
                for index in range(800 + iteration * 4, 804 + iteration * 4):
                    stream.write(FILLER)
                    stream.write(usage(index))
            appends.append(collect(exe, data, AREA / (label + '-append-' + str(iteration) + '.json')))
            idle.append(collect(exe, data, AREA / (label + '-idle-' + str(iteration) + '.json')))
        with sqlite3.connect(data / 'usage.sqlite') as db:
            raw = list(db.execute('SELECT * FROM events ORDER BY id'))
            digests[label] = hashlib.sha256(json.dumps(raw, ensure_ascii=False, separators=(',', ':')).encode()).hexdigest()
        reports[label] = dict(initialization=initialization, appends=appends, unchanged=idle,
                              median_append_ms=statistics.median(x['wall_ms'] for x in appends),
                              median_unchanged_ms=statistics.median(x['wall_ms'] for x in idle))
    assert digests['before'] == digests['after'], 'Raw accounting results differ'
    assert all(x['incremental_files'] == 1 for x in reports['after']['appends'])
    assert all(x['source_bytes'] == 0 and x['updated'] == 0 for x in reports['after']['unchanged'])
    result = dict(status='passed', scope='Identical synthetic 52MB transcript / 800 initial requests / 4 requests per append, copied real 58K-row ledger; 3 fresh processes per case',
                  original_logs_written=False, raw_results_sha256=digests['after'], reports=reports,
                  append_speedup=reports['before']['median_append_ms'] / reports['after']['median_append_ms'],
                  unchanged_speedup=reports['before']['median_unchanged_ms'] / reports['after']['median_unchanged_ms'])
    (AREA.parent / 'controlled-comparison.json').write_text(json.dumps(result, indent=2), encoding='utf-8')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    main()
