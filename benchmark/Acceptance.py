import client,os,json,sys,subprocess as sp,tempfile,ctypes as c,time,statistics,math,uuid
from pathlib import Path
base=Path(__file__).resolve().parent
exe=base.parent/'SwiftDesk.exe'
dest=Path(os.environ.get('SWIFT_RESULTS') or tempfile.mkdtemp())
dest.mkdir(exist_ok=True,parents=True)
def setup(v):
    client.home=Path(tempfile.mkdtemp(dir=dest))
    (client.home/'config.toml').write_text(f"""[mcp_servers.swiftdesk]
command = '{exe}'
enabled = true
startup_timeout_sec = 10
tool_timeout_sec = 30
tools.run.approval_mode = 'prompt'
tools.web.approval_mode = 'prompt'
tools.flow.approval_mode = 'prompt'
env.SWIFTDESK_NODE = '{os.environ['SWIFTDESK_NODE']}'
""",encoding='utf8')
client.config=setup
L=client.Link(1)
t=client.clock
results={}
def call(tool,**d):return L.call(tool,**d)[0]
def error(tool,**d):
    try:call(tool,**d)
    except RuntimeError as e:return str(e)
    raise AssertionError('unexpected success '+tool)
def ready(title,count=1):
    for i in range(50):
        w=call('windows',filter=title)['windows']
        if len(w)==count:return w
        time.sleep(.08)
    raise AssertionError('window count')
def dist(xs):
    return dict(n=len(xs),p50=round(statistics.median(xs),3),p95=round(sorted(xs)[math.ceil(.95*len(xs))-1],3))
def desktop():
    key=uuid.uuid4().hex[:10]
    title='SwiftDesk Bench 7149 '+key
    steps=[dict(op='fill',automationId='sampleBox',text='测试7149'),dict(op='invoke',automationId='Check'),dict(op='wait',name='Matched',timeoutMs=1500)]
    args=dict(expectedTitle=title,activate=True,steps=steps,after='controls')
    assert '没有找到' in error('run',**args)
    ps=[]
    def launch():
        ps.append(sp.Popen([str(base/'Fixture.exe'),key]))
        return ready(title,len(ps))
    try:
        target=launch()[0]
        assert int(target['window'].split(':')[0])==ps[0].pid
        time.sleep(.35)
        hwnd=int(target['window'].split(':')[1])
        for attempt in range(4):
            if c.windll.user32.GetForegroundWindow()==hwnd:break
            time.sleep(1)
            sp.run(['pwsh','-NoProfile','-Command',f'(New-Object -ComObject WScript.Shell).AppActivate({ps[0].pid})'],creationflags=sp.CREATE_NO_WINDOW)
            time.sleep(.2)
        assert c.windll.user32.GetForegroundWindow()==hwnd,'test window not focused'
        r,ms,_=L.call('run',**args)
        assert len(r['completed'])==3 and any(x['name']=='Matched' for x in r['controls'])
        results['batch']=dict(actions=len(r['completed']),roundTripMs=round(ms,3),serverMs=r['elapsedMs'])
        print('batch',results['batch'])
        if phase>=7:incremental(title,target,args,r)
        if phase>=8:
            f=call('flow',**args)
            assert f['route']=='desktop' and len(f['completed'])==3
            error('flow',origin='https://example.invalid',**args)
            results['desktopRoute']=True
        if phase>=9:recovery(title)
        if phase==10:bench(title,args,target)
        launch()
        assert '多个同名' in error('run',**args)
        assert len(call('windows',filter=title,inspect=True)['windows'])==2
        results['missingAndAmbiguous']=True
    finally:
        for p in ps:
            if p.poll() is None:p.terminate()
            p.wait(5)
def incremental(title,target,args,r):
    d=dict(window=target['window'],expectedTitle=title)
    a=call('inspect',**d,since=r['revision'])
    assert a['delta'] and not a['changed'],a
    call('run',**d,steps=[dict(op='invoke',automationId='Reset'),dict(op='wait',name='Count 0')])
    b=call('inspect',**d,since=a['revision'])
    assert b['delta'] and any(x['control']['name']=='Count 0' for x in b['changed'])
    assert not call('inspect',**d,since=a['revision'])['delta']
    fresh=call('inspect',**d)
    assert not call('inspect',**d,since=fresh['revision'],filter='result')['delta']
    size=lambda data:len(json.dumps(data,ensure_ascii=False,separators=(',',':')).encode())
    results['delta']=dict(full=size(fresh),unchanged=size(a),changed=size(b),total=len(fresh['controls']),updated=len(b['changed']))
    print('delta',results['delta'])
def web():
    import threading,http.server
    class Local(http.server.BaseHTTPRequestHandler):
        def log_message(self,*a):pass
        def do_GET(self):
            b=b'''<!doctype html><meta charset="utf-8"><title>SwiftDesk Local Fixture</title>
                <input id="sample"><button id="go" onclick="document.querySelector('#done').textContent=document.querySelector('#sample').value">Check</button>
                <p id="done">Ready</p><input type="password" id="secret">'''
            self.send_response(200)
            self.send_header("Content-Type","text/html")
            self.send_header("Content-Length",str(len(b)))
            self.end_headers()
            self.wfile.write(b)
    with http.server.HTTPServer(('127.0.0.1',0),Local) as server:
        origin='http://127.0.0.1:'+str(server.server_port)
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:
            page=call('web',command='open',url=origin+'/')['page']
            args=dict(page=page,origin=origin)
            actions=[dict(op='fill',selector='#sample',text='swift-accepted'),dict(op='click',selector='#go'),dict(op='read',selector='#done',text='swift-accepted')]
            f,ms,_=L.call('flow',**args,steps=actions)
            assert f['route']=='isolated' and f['completed'][-1]['text']=='swift-accepted'
            error('flow',origin='https://example.invalid',page=page,steps=actions)
            error('flow',**args,steps=[dict(op='read',selector='#secret')])
            error('flow',origin=origin,steps=[dict(op='inspect')])
            results['localWeb']=dict(actions=3,roundTripMs=round(ms,3),blockedWrongOrigin=True,blockedSecret=True,noSharedFallback=True)
            print('web',results['localWeb'])
        finally:
            call('web',command='close')
            server.shutdown()

def recovery(title):
    args=dict(expectedTitle=title)
    steps=[dict(op='invoke',automationId='Add'),dict(op='wait',name='Never present',timeoutMs=120),dict(op='invoke',automationId='Add')]
    r=json.loads(error('run',**args,steps=steps))
    assert len(r['completed'])==1 and r['pending']=={'step':2,'op':'wait'}
    after=call('windows',filter=title,inspect=True)
    assert any(c['name']=='Count 1' for c in after['controls'])
    results['noReplay']=True
def metrics():
    r=call('metrics')
    assert r['selectorHits']>0 and r['errors']>0 and r['counts']['flow.desktop'] and r['counts']['flow.isolated']
    results['metrics']=r
    print('metrics',r)
def bench(title,args,target):
    d=dict(window=target['window'],expectedTitle=title)
    series={'single':[],'batch':[],'verify':[]}
    def one(mode):
        started=t()
        if mode=='verify':
            r=call('run',**dict(args,after='none'))
        elif mode=='batch':
            r=call('run',**args)
        else:
            for j,step in enumerate(args['steps']):
                r=call('run',**d,steps=[step],after='controls' if j==2 else 'none')
        duration=1000*(t()-started)
        if mode=='verify':assert len(r['completed'])==3 and r['completed'][2]['op']=='wait'
        else:assert any(x['name']=='Matched' for x in r['controls'])
        return round(duration,3)
    for name in series:one(name)
    first=client.read(L.h)
    for j in range(24):
        order=list(series)
        for name in order[j%3:]+order[:j%3]:
            call('run',**d,steps=[dict(op='invoke',automationId='Reset'),dict(op='wait',name='Count 0')])
            series[name].append(one(name))
    results['desktopLoad']=client.delta(first,client.read(L.h))
    results['timings']={k:dist(v) for k,v in series.items()}
    results['roundTrips']={'single':3,'batch':1,'verify':1}
    results['samplesMs']=series
    print('bench',results['timings'],results['desktopLoad'])

def main():
    global phase
    ver=call('status')['server']['version']
    phase=10 if ver in ('1.0.0','1.1.0','1.2.0') else int(ver.split('.')[1])
    results['version']=ver
    results['startupMs']=round(L.startup,2)
    desktop()
    if phase>=8:web()
    if phase>=9:metrics()
    if phase==10:
        first=client.read(L.h)
        time.sleep(5)
        results['idle']=client.delta(first,client.read(L.h))
        print('idle',results['idle'])
    results['passed']=True
    print('completed',ver)
try:main()
finally:
    L.close()
    (dest/'acceptance.json').write_text(json.dumps(results,ensure_ascii=False,indent=2),encoding='utf8')
