"""Independent, read-only comparison of native request records and the derived ledger.

Uses Python JSON + Git's native libzstd, independently of C# parsing/accounting.
No source logs, credentials or configuration are written or copied.
"""
import argparse
import ctypes as ct
import datetime as dt
import hashlib
import json
import pathlib
import sqlite3


class Buffer(ct.Structure):
    _fields_ = [("data", ct.c_void_p), ("size", ct.c_size_t), ("pos", ct.c_size_t)]


def zstd_chunks(file, library):
    lib = ct.CDLL(str(library))
    lib.ZSTD_createDStream.restype = ct.c_void_p
    lib.ZSTD_initDStream.argtypes = [ct.c_void_p]
    lib.ZSTD_initDStream.restype = ct.c_size_t
    lib.ZSTD_decompressStream.argtypes = [ct.c_void_p, ct.POINTER(Buffer), ct.POINTER(Buffer)]
    lib.ZSTD_decompressStream.restype = ct.c_size_t
    lib.ZSTD_isError.argtypes = [ct.c_size_t]
    lib.ZSTD_isError.restype = ct.c_uint
    lib.ZSTD_freeDStream.argtypes = [ct.c_void_p]
    stream = lib.ZSTD_createDStream()
    lib.ZSTD_initDStream(stream)
    out = ct.create_string_buffer(131072)
    try:
        while chunk := file.read(131072):
            source = ct.create_string_buffer(chunk)
            incoming = Buffer(ct.cast(source, ct.c_void_p), len(chunk), 0)
            while incoming.pos < incoming.size:
                outgoing = Buffer(ct.cast(out, ct.c_void_p), len(out), 0)
                code = lib.ZSTD_decompressStream(stream, ct.byref(outgoing), ct.byref(incoming))
                if lib.ZSTD_isError(code):
                    raise ValueError("Zstandard decoding failed")
                if outgoing.pos:
                    yield out.raw[:outgoing.pos]
    finally:
        lib.ZSTD_freeDStream(stream)


def lines(path, library):
    with path.open("rb") as file:
        chunks = zstd_chunks(file, library) if path.suffix == ".zst" else iter(lambda: file.read(131072), b"")
        tail = b""
        for chunk in chunks:
            pieces = (tail + chunk).split(b"\n")
            tail = pieces.pop()
            yield from pieces
        if tail:
            yield tail


def matches_fingerprint(path, saved):
    if not saved:
        return False
    fields = saved.split(":")
    if len(fields) not in (5, 6):
        return False
    stat = path.stat()
    ticks = stat.st_mtime_ns // 100 + 621355968000000000
    if fields[1:4] != [str(path.suffix.lower() == ".zst"), str(stat.st_size), str(ticks)]:
        return False
    if len(fields) == 6:
        created = getattr(stat, "st_birthtime_ns", stat.st_ctime_ns) // 100 + 621355968000000000
        if fields[5] != str(created):
            return False
    with path.open("rb") as file:
        count = min(512, stat.st_size)
        ends = file.read(count)
        file.seek(max(0, stat.st_size - count))
        ends += file.read(count)
    return fields[4] == hashlib.sha256(ends).hexdigest().upper()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--home", required=True, type=pathlib.Path)
    parser.add_argument("--data", required=True, type=pathlib.Path)
    parser.add_argument("--out", required=True, type=pathlib.Path)
    parser.add_argument("--zstd-library", type=pathlib.Path, default=pathlib.Path(r"C:\Program Files\Git\mingw64\bin\libzstd.dll"))
    args = parser.parse_args()
    db = sqlite3.connect((args.data / "usage.sqlite").resolve().as_uri() + "?mode=ro", uri=True)
    db.execute("BEGIN")
    known = dict(db.execute("select path,fingerprint from files"))
    observed = {row[0]: row[1:] for row in db.execute("select id,at_ms,input,cached,output,reasoning from events where evidence='逐请求记录'")}
    revised = {row[0] for row in db.execute("select id from events where evidence='逐请求记录 · 已修订'")}
    candidates = {}
    for folder in ("sessions", "archived_sessions"):
        for path in (args.home / folder).rglob("*"):
            if path.is_file() and (path.name.endswith(".jsonl") or path.name.endswith(".jsonl.zst")):
                key = str(path.resolve())
                if key.startswith("\\\\?\\"):
                    key = key[4:]
                if key.endswith(".zst"):
                    key = key[:-4]
                if key not in candidates or path.suffix != ".zst":
                    candidates[key] = path
    expected = {}
    stable = []
    changed = 0
    inherited = 0
    for key, path in candidates.items():
        if not matches_fingerprint(path, known.get(key)):
            changed += 1
            continue
        stable.append(key)
        owner = None
        for line in lines(path, args.zstd_library):
            if not (b'"session_meta"' in line[:200] or b'"token_usage_record"' in line[:200]):
                continue
            try:
                obj = json.loads(line)
            except ValueError:
                continue
            payload = obj.get("payload") or {}
            if obj.get("type") == "session_meta" and owner is None:
                owner = payload.get("id")
            if obj.get("type") != "token_usage_record" or owner is None:
                continue
            if payload.get("thread_id", owner) != owner:
                inherited += 1
                continue
            response = payload.get("response_id")
            usage = payload.get("usage")
            if not response or not isinstance(usage, dict):
                continue
            identity = hashlib.sha256(f"response:{owner}:{response}".encode()).hexdigest().upper()
            if identity in revised:
                continue  # Covered by full/append revision regression tests.
            timestamp = obj.get("timestamp")
            at = None
            if timestamp:
                delta = dt.datetime.fromisoformat(timestamp.replace("Z", "+00:00")) - dt.datetime(1970, 1, 1, tzinfo=dt.timezone.utc)
                at = delta.days * 86400000 + delta.seconds * 1000 + delta.microseconds // 1000
            values = [usage.get(name) for name in ("input_tokens", "cached_input_tokens", "output_tokens", "reasoning_output_tokens")]
            values = [n if isinstance(n, int) and n >= 0 else None for n in values]
            expected[identity] = (at, *values)
    source_ids = set()
    for path in stable:
        source_ids.update(row[0] for row in db.execute("select event_id from file_events where path=?", (path,)))
    missing = set(expected) - set(observed)
    extra = (set(observed) & source_ids) - set(expected)
    differences = sum(observed[key] != value for key, value in expected.items() if key in observed)
    report = {"method": "Python JSON + native Zstandard; compare native request IDs, timestamps and four token fields",
              "stable_files": len(stable), "changed_or_unindexed_files_excluded": changed,
              "independent_native_requests": len(expected), "missing_in_ledger": len(missing),
              "unexpected_native_ledger_requests": len(extra), "numeric_or_timestamp_differences": differences,
              "inherited_native_rows_excluded": inherited, "revised_ledger_ids_outside_scope": len(revised),
              "legacy_boundary": "Legacy request accounting is checked by synthetic parity fixtures, not this native-record audit."}
    report["status"] = "passed" if len(stable) > 50 and len(expected) > 500 and not (missing or extra or differences) else "failed"
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(report, ensure_ascii=False, indent=2))
    db.close()
    return 0 if report["status"] == "passed" else 1


if __name__ == "__main__":
    raise SystemExit(main())
