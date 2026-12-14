"""Development-only oracle: original, hash-pinned Python on synthetic JSONL only."""
import datetime as dt
import hashlib
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tests/reference'))
from history import History

BASE = dt.datetime(2026, 1, 1, tzinfo=dt.timezone.utc)
def stamp(t): return (BASE + dt.timedelta(seconds=t)).isoformat()
def e(t, kind, **payload): return dict(timestamp=stamp(t), type=kind, payload=payload)
def start(t=0, turn='t'): return e(t, 'event_msg', type='task_started', turn_id=turn)
def u(o=100, i=1000, c=750, r=30):
    return dict(input_tokens=i, cached_input_tokens=c, output_tokens=o, reasoning_output_tokens=r)
def rec(t, id='a', usage=None): return e(t, 'token_usage_record', response_id=id, usage=usage if usage is not None else u())
def legacy(t, usage=None, total=100):
    return e(t, 'event_msg', type='token_count', info=dict(last_token_usage=usage or u(), total_token_usage=dict(output_tokens=total)))
def user(t, text): return e(t, 'event_msg', type='user_message', message=text)
def expected(count, output, timed, seconds, rate, cache, caches, inputs, cached):
    return dict(sample_count=count, output_tokens=output, timed_samples=timed, duration_seconds=seconds,
                rate=rate, cache_percent=cache, cache_samples=caches, input_tokens=inputs, cached_input_tokens=cached)

def generate():
    cases = []
    def add(name, records, want, selection=None, difference=None, segments=None):
        paths=[]
        for idx, rows in enumerate(segments or [records]):
            path=ROOT / 'tests/fixtures' / f'{name}-{idx}.jsonl'
            meta=e(0 if idx == 0 else 40, 'session_meta', id=name, model='fixture-model', originator='codex_cli_rs')
            path.write_text(''.join(json.dumps(x, ensure_ascii=False)+'\n' for x in [meta]+rows), encoding='utf8')
            paths.append(str(path.relative_to(ROOT)).replace('\\','/'))
        cases.append(dict(name=name, paths=paths, selection=selection or dict(mode='time', start=stamp(-1), end=stamp(1000)),
                          expected=want, intentional_difference=difference))
    add('weighted', [start(),rec(1,'a',u(100,100,100)),start(1,'b'),rec(10,'b',u(100,900,0))], expected(2,200,2,10,20,10,2,1000,100))
    add('dual-stream', [start(),rec(5),legacy(25,total=1000),rec(26)], expected(1,100,1,5,20,75,1,1000,750))
    add('equal-usage', [start(),rec(5),rec(10,'b')], expected(2,200,2,10,20,75,2,2000,1500))
    add('legacy-reset', [start(),legacy(5),legacy(6),start(10,'b'),legacy(15,u(200),200)], expected(2,300,2,10,30,75,2,2000,1500))
    add('legacy-increase', [start(),legacy(3,total=100),legacy(6,total=200)], expected(2,200,2,6,200/6,75,2,2000,1500))
    add('missing', [rec(0,'unknown',{'output_tokens':50}),start(1),rec(6)], expected(2,150,1,5,20,75,1,1000,750))
    add('cache-invalid', [start(),rec(5,'a',u(100,100,110)),rec(10,'b',u(100,100,0))], expected(2,200,2,10,20,0,1,100,0))
    add('short-duration', [start(),rec(.02)], expected(1,100,0,0,None,75,1,1000,750))
    add('reasoning-subset', [start(),rec(5,'a',u(100,1000,750,80))], expected(1,100,1,5,20,75,1,1000,750))
    add('stream-tools', [start(),e(5,'event_msg',type='item_completed',item={'type':'Reasoning'},started_at_ms=BASE.timestamp()*1000+2000),
        e(7,'response_item',type='custom_tool_call',call_id='c'),rec(7),e(107,'response_item',type='custom_tool_call_output',call_id='c'),
        e(110,'event_msg',type='item_completed',item={'type':'AgentMessage'},started_at_ms=BASE.timestamp()*1000+108000),rec(112,'b',u(80))], expected(2,180,2,9,20,75,2,2000,1500))
    msgs=[user(0,'same question'),start(),rec(5),user(10,'same question'),start(10,'b'),rec(15,'b'),user(20,'stop'),start(20,'c'),rec(25,'c')]
    add('messages', msgs, expected(2,200,2,10,20,75,2,2000,1500),dict(mode='messages',first_index=0,last_index=1))
    add('inclusive-time', [start(),rec(5),rec(10,'b')], expected(1,100,1,5,20,75,1,1000,750),dict(mode='time',start=stamp(5),end=stamp(5)))
    add('resume', [], expected(2,300,1,5,20,75,2,2000,1500),segments=[[start(),rec(5)], [rec(5),rec(50,'b',u(200))]])
    add('overlap', [], expected(2,200,2,10,20,75,2,2000,1500),segments=[[start(),rec(5),rec(10,'b')],[rec(5),rec(10,'b')]])
    add('model-switch', [e(0,'turn_context',model='model-a'),start(),rec(5),e(6,'turn_context',model='model-b'),start(6,'b'),rec(10,'b')], expected(2,200,2,9,200/9,75,2,2000,1500))
    # Independent regressions: upstream retains a stale boundary after completion/resume.
    add('completed-gap', [start(),rec(5),e(6,'event_msg',type='task_complete'),rec(100,'b')], expected(2,200,1,5,20,75,2,2000,1500),
        difference='Clear request boundary on task completion; unknown next-request start must not include idle time.')
    add('reverse-stream', [start(),legacy(5),rec(5.1)], expected(1,100,1,5,20,75,1,1000,750),
        difference='Pair a legacy sample with a near-time response record in reverse emission order.')
    add('delayed-tool-usage', [start(),e(1,'response_item',type='function_call',call_id='c'),rec(10),
        e(20,'response_item',type='function_call_output',call_id='c'),rec(25,'b')], expected(2,200,2,6,200/6,75,2,2000,1500),
        difference='Stop generation timing at tool-call dispatch when usage is logged after tool execution has begun.')
    add('legacy-resume-same-total', [], expected(2,200,2,9,200/9,75,2,2000,1500),
        segments=[[start(),legacy(5)],[start(41,'resumed'),legacy(45)]],
        difference='Resume metadata resets the legacy cumulative-counter baseline even when the first new total equals the old total.')
    durations = {'weighted':[1000,9000], 'dual-stream':[5000], 'equal-usage':[5000,5000],
        'legacy-reset':[5000,5000], 'legacy-increase':[3000,3000], 'missing':[None,5000],
        'cache-invalid':[5000,5000], 'short-duration':[20], 'reasoning-subset':[5000],
        'stream-tools':[5000,4000], 'messages':[5000,5000,5000], 'inclusive-time':[5000,5000],
        'resume':[5000,None], 'overlap':[5000,5000], 'model-switch':[5000,4000],
        'completed-gap':[5000,None], 'reverse-stream':[5000], 'delayed-tool-usage':[1000,5000], 'legacy-resume-same-total':[5000,4000]}
    for case in cases:
        case['expected_durations_ms'] = durations[case['name']]
        case['expected']['reasoning_tokens'] = 80 if case['name']=='reasoning-subset' else 30 if case['name']=='missing' else 30*case['expected']['sample_count']
    target=ROOT/'tests/fixtures/cases.json'
    target.write_text(json.dumps(cases,indent=2)+'\n',encoding='utf8')
    return cases

def close(a,b):
    return a == b if a is None or b is None else abs(a-b) <= 1e-8*max(1,abs(b))

def run():
    hashes=json.loads((ROOT/'tests/reference/provenance.json').read_text())['sha256']
    for name, digest in hashes.items():
        assert hashlib.sha256((ROOT/'tests/reference'/name).read_bytes()).hexdigest()==digest, 'Oracle changed: '+name
    cases=generate()
    report=[]
    csharp=None
    if '--csharp' in sys.argv:
        dll=ROOT/'tests/CodexTokenMonitor.Tests/bin/Release/net10.0-windows/win-x64/CodexTokenMonitor.Tests.dll'
        result=subprocess.run(['dotnet',str(dll),'--parity',str(ROOT/'tests/fixtures/cases.json')],capture_output=True,text=True,check=True)
        csharp=json.loads(result.stdout)
    for case in cases:
        history=History([ROOT/p for p in case['paths']])
        selection=dict(case['selection'])
        if selection['mode']=='messages':
            selection['first_id']=history.messages[selection.pop('first_index')]['id']
            selection['last_id']=history.messages[selection.pop('last_index')]['id']
        actual=history.calculate(selection)
        selected = history.samples
        if selection['mode']=='time':
            from metrics import timestamp_ms
            selected = [s for s in selected if timestamp_ms(selection['start']) <= s['measured_at_ms'] <= timestamp_ms(selection['end'])]
        else:
            a = actual['bounds']['first']['at_ms']
            last_index = next(i for i,m in enumerate(history.messages) if m['id']==selection['last_id'])
            b = history.messages[last_index+1]['at_ms'] if last_index+1<len(history.messages) else float('inf')
            selected = [s for s in selected if a <= s['measured_at_ms'] < b]
        actual['reasoning_tokens'] = sum(s['reasoning_output_tokens'] for s in selected)
        differences={key:dict(python=actual[key], independent=value) for key,value in case['expected'].items() if not close(actual[key],value)}
        if differences and not case['intentional_difference']: raise AssertionError((case['name'],differences))
        if case['intentional_difference'] and not differences: raise AssertionError('Expected upstream defect not reproduced')
        if csharp is not None:
            for key,value in case['expected'].items():
                assert close(csharp[case['name']][key],value),(case['name'],key,csharp[case['name']][key],value)
            for key in case['expected']:
                if key not in differences: assert close(csharp[case['name']][key],actual[key]),(case['name'],key)
            cs=csharp[case['name']]
            assert len(cs['durations_ms'])==len(case['expected_durations_ms']),case['name']
            for value, want in zip(cs['durations_ms'],case['expected_durations_ms']): assert close(value,want),(case['name'],'duration',value,want)
            for key in ('start_ms','end_ms'):
                want = actual['bounds'].get(key)
                if selection['mode']=='messages':
                    want = a if key=='start_ms' else b if b!=float('inf') else None
                assert close(cs[key],want),(case['name'],key,cs[key],want)
            if not differences:
                for value, want in zip(cs['durations_ms'],[s['duration_ms'] for s in history.samples]): assert close(value,want)
        report.append(dict(name=case['name'],status='passed',python=actual,independent=case['expected'],
            independent_durations_ms=case['expected_durations_ms'],differences=differences,reason=case['intentional_difference']))
    out=ROOT/'artifacts/verification'
    out.mkdir(parents=True,exist_ok=True)
    (out/('parity.json' if csharp else 'oracle-baseline.json')).write_text(json.dumps(dict(csharp_checked=csharp is not None,cases=report),indent=2),encoding='utf8')
    print(f'PASS: {len(cases)} synthetic scenarios; C# compared: {csharp is not None}; {sum(bool(x["differences"]) for x in report)} documented upstream differences')

if __name__=='__main__': run()
