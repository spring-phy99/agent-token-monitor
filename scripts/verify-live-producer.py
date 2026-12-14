"""Real Codex app-server + loopback mock responses; no paid model requests."""
import argparse, contextlib, datetime, http.server, json, os, pathlib, queue, shutil, socket, sqlite3, subprocess, threading, time, urllib.request

parser=argparse.ArgumentParser()
parser.add_argument('--app-dir',required=True)
parser.add_argument('--codex',default=shutil.which('codex'))
a=parser.parse_args()
root=pathlib.Path(__file__).resolve().parents[1]
area=root/'artifacts/tests'/('live-producer-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S'))
area.mkdir(parents=True)
home=area/'home'; home.mkdir()
project=area/'project'; project.mkdir()
data=area/'data'; app=pathlib.Path(a.app_dir).resolve()/'CodexTokenMonitor.exe'
if not app.is_file() or not a.codex: raise SystemExit('Required local executable not found')
with socket.socket() as s: s.bind(('127.0.0.1',0)); port=s.getsockname()[1]
requests=[];telemetry_shapes=[]
class Fake(http.server.BaseHTTPRequestHandler):
 def log_message(self,*args): pass
 def do_GET(self):
  body=json.dumps({'data':[]}).encode();self.send_response(200);self.send_header('Content-Type','application/json');self.send_header('Content-Length',str(len(body)));self.end_headers();self.wfile.write(body)
 def do_POST(self):
  raw=self.rfile.read(int(self.headers.get('Content-Length','0')))
  if self.path.rstrip('/')=='/v1/logs':
   payload=json.loads(raw)
   sample={'root_keys':list(payload),'completed':[]}
   for resource in payload.get('resourceLogs',payload.get('resource_logs',[])):
    for scope in resource.get('scopeLogs',resource.get('scope_logs',[])):
     for record in scope.get('logRecords',scope.get('log_records',[])):
      fields={v['key']:v['value'] for v in record.get('attributes',[])}
      if 'completed' in str(fields.get('event.kind','')):
       sample['completed'].append({'record_keys':list(record),'fields':{k:v for k,v in fields.items() if k in ('event.name','event.kind','input_token_count','output_token_count','cached_token_count','reasoning_token_count')},'has_thread':'conversation.id' in fields})
   telemetry_shapes.append(sample)
   req=urllib.request.Request('http://127.0.0.1:'+str(port)+'/v1/logs',data=raw,headers={'Content-Type':self.headers.get('Content-Type','application/json'),'X-Codex-Token-Monitor':self.headers.get('X-Codex-Token-Monitor','')})
   try:
    with urllib.request.urlopen(req,timeout=4) as reply:result=reply.read();code=reply.status
   except urllib.error.HTTPError as error:result=error.read();code=error.code
   self.send_response(code);self.send_header('Content-Type','application/json');self.send_header('Content-Length',str(len(result)));self.end_headers();self.wfile.write(result);return
  if self.path.rstrip('/') not in ('/v1/responses','/responses'): self.send_error(404);return
  side=b'SIDE_USAGE_FIXTURE' in raw
  usage={'input_tokens':2000 if side else 1000,'output_tokens':200 if side else 100,'input_tokens_details':{'cached_tokens':1500 if side else 800},'output_tokens_details':{'reasoning_tokens':40 if side else 20}}
  usage['total_tokens']=usage['input_tokens']+usage['output_tokens']
  requests.append({'side':side,'usage':usage})
  ident='resp_fixture_'+str(len(requests)); item={'id':'msg_'+ident,'type':'message','role':'assistant','status':'completed','content':[{'type':'output_text','text':'OK','annotations':[]}]}
  response={'id':ident,'object':'response','created_at':int(time.time()),'status':'completed','model':'monitor-fixture','output':[item],'usage':usage}
  events=[{'type':'response.created','response':{'id':ident,'status':'in_progress'}},{'type':'response.output_item.added','output_index':0,'item':dict(item,content=[],status='in_progress')},{'type':'response.output_text.delta','item_id':item['id'],'output_index':0,'content_index':0,'delta':'OK'},{'type':'response.output_item.done','output_index':0,'item':item},{'type':'response.completed','response':response}]
  body=''.join('event: '+e['type']+'\ndata: '+json.dumps(e)+'\n\n' for e in events).encode()
  self.send_response(200);self.send_header('Content-Type','text/event-stream');self.send_header('Content-Length',str(len(body)));self.end_headers();self.wfile.write(body)
fake=http.server.ThreadingHTTPServer(('127.0.0.1',0),Fake)
threading.Thread(target=fake.serve_forever,daemon=True).start()
base_config='model = "monitor-fixture"\nmodel_provider = "fixture"\napproval_policy = "never"\nsandbox_mode = "read-only"\n[features]\nplugins = false\nremote_plugin = false\nplugin_sharing = false\n[analytics]\nenabled = false\n[model_providers.fixture]\nname = "Loopback-only validation"\nbase_url = "http://127.0.0.1:'+str(fake.server_port)+'/v1"\nwire_api = "responses"\nrequires_openai_auth = false\n'
(home/'config.toml').write_text(base_config,encoding='utf-8')
configure=subprocess.run(['pwsh.exe','-NoProfile','-ExecutionPolicy','Bypass','-File',str(root/'scripts/install-live-capture.ps1'),'-Executable',str(app),'-CodexHome',str(home),'-DataDirectory',str(data),'-Port',str(port),'-ConfigureOnly'],capture_output=True,text=True,encoding='utf-8',errors='replace')
if configure.returncode: raise RuntimeError('Isolated configuration failed: '+configure.stderr[-1500:])
cfg_path=home/'config.toml';cfg_path.write_text(cfg_path.read_text(encoding='utf-8').replace('http://127.0.0.1:'+str(port)+'/v1/logs','http://127.0.0.1:'+str(fake.server_port)+'/v1/logs'),encoding='utf-8')
key=(data/'live-collector.key').read_text().strip()
collector=subprocess.Popen([str(app),'--live-collector','--data-dir',str(data),'--port',str(port)],creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
def health():
 try:
  with urllib.request.urlopen('http://127.0.0.1:'+str(port)+'/health',timeout=1) as r:return json.load(r).get('collector')=='CodexTokenMonitor'
 except Exception:return False
until=time.time()+12
while not health() and time.time()<until:time.sleep(.1)
if not health():raise RuntimeError('Local collector did not start')
env=os.environ.copy();env['CODEX_HOME']=str(home)
for name in ('OPENAI_API_KEY','CODEX_API_KEY','OPENAI_BASE_URL','CHATGPT_BASE_URL'):env.pop(name,None)
errors=open(area/'codex-stderr.txt','w',encoding='utf-8')
server=None
report={'status':'failed','local_mock_only':True,'original_codex_home_untouched':True}
try:
 server=subprocess.Popen([a.codex,'app-server','--listen','stdio://'],cwd=project,env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=errors,text=True,encoding='utf-8',creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
 messages=queue.Queue(); backlog=[]; seq=0
 def read():
  for line in server.stdout:
   try:messages.put(json.loads(line))
   except json.JSONDecodeError:pass
 threading.Thread(target=read,daemon=True).start()
 def wait(predicate,timeout=30):
  until=time.time()+timeout
  for i,m in enumerate(backlog):
   if predicate(m):return backlog.pop(i)
  while time.time()<until:
   try:m=messages.get(timeout=.3)
   except queue.Empty:
    if server.poll() is not None:raise RuntimeError('Codex exited early')
    continue
   if predicate(m):return m
   backlog.append(m)
  raise TimeoutError('Expected app-server event did not arrive')
 def rpc(method,params):
  global seq
  seq+=1;ident=seq;server.stdin.write(json.dumps({'id':ident,'method':method,'params':params})+'\n');server.stdin.flush()
  value=wait(lambda m:m.get('id')==ident)
  if 'error' in value:raise RuntimeError(method+': '+json.dumps(value['error']))
  return value['result']
 rpc('initialize',{'clientInfo':{'name':'monitor_usage_fixture','version':'1.0'},'capabilities':{'experimentalApi':True}})
 server.stdin.write(json.dumps({'method':'initialized','params':{}})+'\n');server.stdin.flush()
 parent=rpc('thread/start',{'cwd':str(project),'model':'monitor-fixture','modelProvider':'fixture','approvalPolicy':'never','sandbox':'read-only'})['thread']['id']
 rpc('turn/start',{'threadId':parent,'input':[{'type':'text','text':'PARENT_USAGE_FIXTURE Reply OK.'}]})
 finished=wait(lambda m:m.get('method')=='turn/completed' and m.get('params',{}).get('threadId')==parent)
 assert finished['params']['turn']['status']=='completed',finished
 side_thread=rpc('thread/fork',{'threadId':parent,'ephemeral':True,'excludeTurns':True})['thread']
 side=side_thread['id']
 assert side_thread.get('ephemeral') is True
 rpc('turn/start',{'threadId':side,'input':[{'type':'text','text':'SIDE_USAGE_FIXTURE Reply OK.'}]})
 finished=wait(lambda m:m.get('method')=='turn/completed' and m.get('params',{}).get('threadId')==side)
 assert finished['params']['turn']['status']=='completed',finished
 rpc('thread/unsubscribe',{'threadId':side})
 until=time.time()+20
 while time.time()<until:
  with sqlite3.connect(data/'usage.sqlite') as db:
   count=db.execute('select count(*) from live_usage where thread_id=?',(side,)).fetchone()[0]
  if count:break
  time.sleep(.2)
 assert count==1,'Expected one side response in live usage, got '+str(count)
 server.stdin.close();server.wait(timeout=15)
 result=subprocess.run(['dotnet',str(app.with_suffix('.dll')),'--collect','--codex-home',str(home),'--data-dir',str(data),'--report',str(area/'collection.json')],capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=30)
 if result.returncode:raise RuntimeError('Fixture collection failed: '+result.stderr[-1000:])
 audit=area/'audit.json';tests=root/'tests/CodexTokenMonitor.Tests/bin/Release/net10.0-windows/win-x64/CodexTokenMonitor.Tests.dll'
 result=subprocess.run(['dotnet',str(tests),'--audit-accounting',str(data),str(audit)],capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=20)
 if result.returncode:raise RuntimeError('Audit failed: '+result.stderr[-1000:])
 totals=json.loads(audit.read_text(encoding='utf-8-sig'))['totals']
 assert totals['Requests']==2 and totals['Total']==3300 and totals['Cached']==2300 and totals['Output']==300,totals
 with sqlite3.connect(data/'usage.sqlite') as db:
  persisted=db.execute('select count(*) from events where thread_id=?',(side,)).fetchone()[0]
  side_usage=db.execute('select input,cached,output,reasoning from live_usage where thread_id=?',(side,)).fetchone()
  assert persisted==0 and side_usage==(2000,1500,200,40),(persisted,side_usage)
 assert not list(home.glob('sessions/**/rollout-*'+side+'*.jsonl'))
 assert len(requests)==2,requests
 report.update(status='passed',codex_version=subprocess.check_output([a.codex,'--version'],text=True).strip(),mock_model_calls=len(requests),ephemeral_side_closed=True,side_rollout_records=0,side_token_total=2200,merged_requests=totals['Requests'],merged_tokens=totals['Total'],cached_tokens=totals['Cached'],output_tokens=totals['Output'])
 print('PASS: real Codex ephemeral-fork response captured after side close; two mock requests, 3300 merged tokens, no duplicate parent usage.')
except BaseException as error:
 report['error']=type(error).__name__+': '+str(error)
 print('Telemetry schema:',json.dumps(telemetry_shapes[-5:]))
 errors.flush();print((area/'codex-stderr.txt').read_text(encoding='utf-8',errors='replace')[-2500:])
 raise
finally:
 if server is not None and server.poll() is None:
  with contextlib.suppress(Exception):server.stdin.close()
  with contextlib.suppress(Exception):server.wait(timeout=5)
  if server.poll() is None:server.terminate();server.wait(timeout=5)
 errors.close();fake.shutdown();fake.server_close()
 with contextlib.suppress(Exception):
  req=urllib.request.Request('http://127.0.0.1:'+str(port)+'/control/stop',method='POST',headers={'X-Codex-Token-Monitor':key},data=b'')
  urllib.request.urlopen(req,timeout=3).close()
 with contextlib.suppress(Exception):collector.wait(timeout=5)
 if collector.poll() is None:collector.terminate();collector.wait(timeout=5)
 (root/'artifacts/verification/live-producer.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
