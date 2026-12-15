import os,sys,subprocess as sp, time,json,tomllib,queue,threading,atexit,hashlib
from pathlib import Path
base=Path(__file__).resolve().parent
import shutil
app=Path(os.environ.get('SD_CODEX') or shutil.which('codex.exe') or 'codex.exe')
import ctypes as c,statistics as st,math
from ctypes import wintypes as w
sys.stdout.reconfigure(encoding='utf8')
if os.environ.get('SD_CODEX'): app=Path(os.environ['SD_CODEX'])
clock=time.perf_counter

class Link:
 def __init__(self,ver):
    config(ver)
    before=pids()
    self.t0=clock()
    self.seq=0
    self.q=queue.Queue()
    self.proc=sp.Popen([str(app),'app-server','--stdio'],env={**os.environ,'CODEX_HOME':str(home)},cwd=base,stdin=sp.PIPE,stdout=sp.PIPE,stderr=open(home/'cli.stderr','wb'),creationflags=sp.CREATE_NO_WINDOW)
    atexit.register(self.close)
    threading.Thread(target=self.read,daemon=True).start()
    r=self.rpc('initialize',{'clientInfo':{'name':'swift_benchmark','version':'0.1'},'capabilities':{'experimentalApi':True}})
    self.send({'method':'initialized'})
    self.thread=self.rpc('thread/start',{'cwd':str(base),'ephemeral':True})['thread']['id']
    for i in range(30):
        rows=self.rpc('mcpServerStatus/list',{'threadId':self.thread,'serverName':'swiftdesk'})['data']
        if rows and rows[0]['runtimeStatus'] in ('connected','failed'):break
        time.sleep(.1)
    print('MCP',[(r['name'],r['runtimeStatus'],r['serverInfo'],list(r['tools']),r['toolsError']) for r in rows],round((clock()-self.t0)*1000,1),'ms',flush=True)
    assert rows and rows[0]['runtimeStatus']=='connected'
    assert rows[0]['serverInfo']['version']=='1.2.0'
    self.startup=(clock()-self.t0)*1000
    fresh=pids()-before
    assert len(fresh)==1,len(fresh)
    self.pid=fresh.pop()
    self.h=proc(self.pid)
 def read(self):
    for line in self.proc.stdout:
        x=json.loads(line)
        if 'id' in x:self.q.put(x)
    self.q.put(None)
 def send(self,d):
    self.proc.stdin.write((json.dumps(d)+'\n').encode());self.proc.stdin.flush()
 def rpc(self,m,p):
    self.seq+=1
    self.send({'id':self.seq,'method':m,'params':p})
    x=self.q.get(timeout=40)
    if x is None:raise RuntimeError('Codex process ended')
    if 'method' in x:raise RuntimeError('Additional request: '+x['method'])
    if 'error' in x:raise RuntimeError(x['error']['message'][:350])
    assert x['id']==self.seq
    return x['result']
 def call(self,tool,**args):
    start=clock()
    x=self.rpc('mcpServer/tool/call',{'threadId':self.thread,'server':'swiftdesk','tool':tool,'arguments':args})
    dt=(clock()-start)*1000
    if x.get('isError'):raise RuntimeError(str(x['content'][0].get('text',''))[:550])
    return json.loads(x['content'][0]['text']),dt,x['content'][1:]
 def close(self):
    if self.proc.poll() is None:
        self.proc.stdin.close()
        try:self.proc.wait(6)
        except sp.TimeoutExpired:self.proc.terminate()
class Mem(c.Structure):
 _fields_=[('cb',w.DWORD),('faults',w.DWORD)]+[(k,c.c_size_t) for k in ['peak','ws','pp','p','pn','n','pf','pkf','private']]
k=c.WinDLL('kernel32',use_last_error=True)
k.OpenProcess.restype=w.HANDLE
def proc(pid):
 h=k.OpenProcess(0x410,False,pid)
 if not h:raise c.WinError(c.get_last_error())
 return c.c_void_p(h)
def read(h):
 m=Mem()
 a,b,d,e=[c.c_ulonglong() for _ in range(4)]
 if not (k.GetProcessTimes(h,c.byref(a),c.byref(b),c.byref(d),c.byref(e)) and c.windll.psapi.GetProcessMemoryInfo(h,c.byref(m),c.sizeof(m))):raise c.WinError(c.get_last_error())
 return [clock(),(d.value+e.value)/10000,m.ws/1048576,m.private/1048576,m.peak/1048576]
def delta(x,y):
 elapsed=(y[0]-x[0])*1000
 return dict(ms=round(elapsed,3),cpu_ms=round(y[1]-x[1],3),pct=round((y[1]-x[1])*100/(elapsed*os.cpu_count()),3),ws=round(y[2],2),private=round(y[3],2),peak=round(y[4],2))
def pids():
 out=sp.check_output(['tasklist','/FI','IMAGENAME eq SwiftDesk.exe','/FO','CSV','/NH'],creationflags=sp.CREATE_NO_WINDOW)
 return {int(s.split(b'","')[1]) for s in out.splitlines() if s.lower().startswith(b'"swiftdesk.exe"')}
class Entry(c.Structure):
 _fields_=[('size',w.DWORD),('usage',w.DWORD),('pid',w.DWORD),('heap',c.c_size_t),('module',w.DWORD),('threads',w.DWORD),('parent',w.DWORD),('base',w.LONG),('flags',w.DWORD),('exe',w.WCHAR*260)]
