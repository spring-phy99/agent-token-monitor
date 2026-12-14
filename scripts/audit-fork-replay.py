"""Read-only ancestor-checkpoint oracle for the July hatch-pet replay issue.

Matches turn IDs plus all last/cumulative token counters against ancestors,
independently of the C# original-start/UUID ownership rule. No message bodies
are retained. Source hashes before/after prove the compressed inputs unchanged.
"""
import collections
import datetime as dt
import hashlib
import importlib.util
import json
import pathlib
import sqlite3

ROOT = pathlib.Path(__file__).resolve().parent.parent
spec = importlib.util.spec_from_file_location("history_audit", ROOT / "scripts/audit-history.py")
reader = importlib.util.module_from_spec(spec)
spec.loader.exec_module(reader)
LIB = pathlib.Path(r"C:\Program Files\Git\mingw64\bin\libzstd.dll")
manifest = ROOT / "artifacts/verification/july12-audit-sources.json"
if manifest.exists():
    paths = [pathlib.Path(p) for p in json.loads(manifest.read_text(encoding="utf-8"))]
else:
    old_database = ROOT / "artifacts/preview/data/usage.sqlite"
    old_db = sqlite3.connect("file:" + old_database.as_posix() + "?mode=ro", uri=True)
    paths = [pathlib.Path(row[0]) for row in old_db.execute("""select distinct f.path from file_events f
        join events e on e.id=f.event_id where e.project like '%hatch-pet%'""")]
    manifest.write_text(json.dumps([str(p) for p in paths], ensure_ascii=False, indent=2), encoding="utf-8")
loaded = {}
hashes = {}


def usage_tuple(value):
    return tuple((value or {}).get(k) for k in ("input_tokens", "cached_input_tokens", "output_tokens", "reasoning_output_tokens"))


def load(logical):
    path = logical if logical.exists() else pathlib.Path(str(logical) + ".zst")
    hashes[str(path)] = hashlib.sha256(path.read_bytes()).hexdigest()
    owner = fork = turn = None
    project = ""
    records = []
    for line in reader.lines(path, LIB):
        if not any(k in line[:180] for k in (b'"session_meta"', b'"turn_context"', b'"event_msg"')):
            continue
        try:
            event = json.loads(line)
        except ValueError:
            continue
        value = event.get("payload") or {}
        kind = event.get("type")
        if kind == "session_meta" and owner is None:
            owner, fork = value.get("id"), value.get("forked_from_id")
            project = value.get("cwd") or ""
        elif kind == "turn_context" or kind == "event_msg" and value.get("type") in ("task_started", "turn_started"):
            turn = value.get("turn_id") or turn
            if kind == "turn_context":
                project = value.get("cwd") or project
        elif kind == "event_msg" and value.get("type") == "token_count" and value.get("info"):
            info = value["info"]
            last, total = usage_tuple(info.get("last_token_usage")), usage_tuple(info.get("total_token_usage"))
            if last[0] is not None and last[2] is not None:
                records.append((event.get("timestamp"), turn, last, total, project))
    loaded[owner] = (fork, records)


for path in paths:
    load(path)
missing_ancestors = sorted({fork for fork, _ in loaded.values() if fork and fork not in loaded})
if missing_ancestors:
    raise RuntimeError("Audit requires retained ancestor sources: " + str(missing_ancestors))
expected = collections.defaultdict(lambda: dict(requests=0, input=0, cached=0, output=0, reasoning=0))
per_owner = collections.Counter()
excluded = 0
excluded_tokens = 0
for owner, (fork, records) in loaded.items():
    ancestors = set()
    seen_parents = set()
    while fork and fork not in seen_parents:
        seen_parents.add(fork)
        fork, parent_records = loaded[fork]
        ancestors.update((turn, last, total) for _, turn, last, total, _ in parent_records)
    previous_total = None
    seen = set()
    for timestamp, turn, last, total, project in records:
        if (turn, last, total) in ancestors:
            excluded += 1
            excluded_tokens += last[0] + last[2]
            continue
        if (timestamp, turn, last, total) in seen:
            continue
        seen.add((timestamp, turn, last, total))
        repeated = any(x is not None for x in total) and total == previous_total
        previous_total = total
        if repeated:
            continue
        if "hatch-pet" not in project:
            continue
        day = dt.datetime.fromisoformat(timestamp.replace("Z", "+00:00")).astimezone(dt.timezone(dt.timedelta(hours=8))).date().isoformat()
        bucket = expected[day]
        bucket["requests"] += 1
        per_owner[(owner, day)] += 1
        for key, count in zip(("input", "cached", "output", "reasoning"), last):
            bucket[key] += count or 0
for bucket in expected.values():
    bucket["tokens"] = bucket["input"] + bucket["output"]
database = ROOT / "artifacts/verification/history4-audit-data/usage.sqlite"
db = sqlite3.connect("file:" + database.as_posix() + "?mode=ro", uri=True)
db.row_factory = sqlite3.Row
actual = {row["day"]: {k: row[k] for k in ("requests", "input", "cached", "output", "reasoning", "tokens")}
          for row in db.execute("""select date(at_ms/1000,'unixepoch','+8 hours') day,count(*) requests,
              sum(input) input,sum(cached) cached,sum(output) output,sum(reasoning) reasoning,sum(input+output) tokens
              from events where project like '%hatch-pet%' group by day""")}
actual_owner = {(r[0], r[1]): r[2] for r in db.execute("select thread_id,date(at_ms/1000,'unixepoch','+8 hours'),count(*) from events where project like '%hatch-pet%' group by 1,2")}
unchanged = all(hashlib.sha256(pathlib.Path(p).read_bytes()).hexdigest() == h for p, h in hashes.items())
report = dict(status="passed" if dict(expected) == actual and unchanged else "failed",
              method="Ancestor turn ID + last/cumulative token checkpoint equality; no outer-time or UUID ownership inference",
              physical_sources=len(hashes), source_sha256_unchanged=unchanged, source_sha256=hashes,
              copied_notifications=excluded, copied_notification_tokens=excluded_tokens,
              independent_expected=dict(expected), csharp_ledger=actual,
              differing_owners=[dict(owner=k[0], day=k[1], oracle=v, ledger=actual_owner.get(k, 0)) for k,v in per_owner.items() if v != actual_owner.get(k,0)],
              boundary="Retained local records; not a completeness claim for missing logs or an invoice")
out = ROOT / "artifacts/verification/july12-independent-replay-audit.json"
out.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps({k: v for k, v in report.items() if k != "source_sha256"}, ensure_ascii=True, indent=2))
raise SystemExit(report["status"] != "passed")
