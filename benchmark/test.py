from pathlib import Path
import sys,os,json,threading,math,statistics as stats,subprocess as sp,time,ctypes as c
root=Path(__file__).resolve().parent
import tempfile
appDir=root.parent
root=Path(os.environ.get('SWIFT_RESULTS',tempfile.mkdtemp(prefix='SwiftDeskBench-')))
print('output',root)
from client import Link,clock,k,proc,read
import client
binDir=appDir
if os.environ.get('SWIFT_BIN'):binDir=Path(os.environ['SWIFT_BIN'])
def setup(ver):
    client.home=root/('host'+str(len(clients)))
    client.home.mkdir(exist_ok=True)
    (client.home/'config.toml').write_text("[mcp_servers.swiftdesk]\ncommand = '"+str(binDir/'SwiftDesk.exe')+"'\nenabled = true\ntool_timeout_sec = 30\ntools.run.approval_mode = 'prompt'\ntools.web.approval_mode = 'prompt'\ntools.flow.approval_mode = 'prompt'\n",encoding='utf8')
client.config=setup
clients={}
def start(lane):
    link=Link(5);clients[lane]=link
    return link
def check(link):
    s=link.call('status')[0]
    print('state',s['server'],s['child'],flush=True)
    return s['child']
def windows(link,lane):
    title='SwiftDesk Input Probe | '+lane
    w=link.call('windows',desktop=lane,filter=title)[0]['windows']
    assert len(w)==1 and w[0]['title']==title
    return dict(desktop=lane,window=w[0]['window'],expectedTitle=title)
def sample(ids):
    total=[0.,0.,0.,0]
    for pid in ids:
        try:h=proc(pid)
        except OSError:continue
        try:
            m=read(h)
            for n in range(3):total[n]+=m[n+1]
            total[3]+=1
        except OSError:pass
        finally:k.CloseHandle(h)
    return [round(t,3) for t in total]
def groupids(session=None):
    script="$x=Get-Process | Where-Object { $_.ProcessName -in 'DesktopHost','SwiftDesk','InputProbe','DeskPreview'"+(" -or $_.SessionId -eq "+str(session) if session else "")+" }; $x | Select-Object Id,SessionId,ProcessName | ConvertTo-Json -Compress"
    p=json.loads(sp.check_output(['pwsh','-NoProfile','-Command',script],creationflags=sp.CREATE_NO_WINDOW))
    host=[r['Id'] for r in p if r['ProcessName']=='DesktopHost' and r['SessionId']==parentId]
    child=[r['Id'] for r in p if r['SessionId']==session]
    worker=[r['Id'] for r in p if r['SessionId']==session and r['ProcessName']=='SwiftDesk']
    preview=[r['Id'] for r in p if r['ProcessName']=='DeskPreview']
    return {'mcp':[l.pid for l in clients.values()],'connection':host,'preview':preview,'worker':worker,'childSession':child,'testWindows':[r['Id'] for r in p if r['ProcessName']=='InputProbe']}
def snapshot(groups):
    return dict(t=clock(),**{name:sample(ids) for name,ids in groups.items() if ids})
def summarize(samples):
    result={}
    dt=samples[-1]['t']-samples[0]['t']
    for g in samples[0]:
        if g=='t':continue
        v=[s[g] for s in samples]
        cpu=v[-1][0]-v[0][0]
        result[g]=dict(count=v[0][3],cpuMs=round(cpu,2),cpuPct=round(0.1*cpu/dt/os.cpu_count(),3),meanWS=round(stats.mean(t[1] for t in v),2),peakWS=round(max(t[1] for t in v),2),meanPrivate=round(stats.mean(t[2] for t in v),2))
    return dict(seconds=round(dt,3),metrics=result)
def idle(groups,duration=5):
    s=[snapshot(groups)]
    while clock()-s[0]['t']<duration:
        time.sleep(.18)
        s.append(snapshot(groups))
    return summarize(s)
def lat(a):
    return [round(f(a),2) for f in (min,stats.median,stats.mean,lambda z:sorted(z)[math.ceil(.95*len(z))-1],max)]
def events(lane):
    p=root/(lane+'.log')
    return [x.split('|') for x in p.read_text(encoding='utf8').splitlines()]
def run():
    global parentId
    mode=sys.argv[1]
    m=start('main');s=check(m);parentId=s['parent']
    if mode=='check':
        args=dict(desktop='child',filter='SwiftDesk Input Probe')
        if not s['session']:
            try:m.call('windows',**args);raise AssertionError('fell back')
            except RuntimeError as err:assert '未连接独立桌面' in str(err)
        print('isolation check OK')
        groups=groupids(s['session'])
        print('waiting idle',idle(groups))
        return
    lanes=['main'] if mode=='main' else ['main','child']
    if len(lanes)==2:
        assert s['ready']
        start('child')
    oldpos=c.wintypes.POINT()
    c.windll.user32.GetCursorPos(c.byref(oldpos))
    main=sp.Popen([str(binDir/'InputProbe.exe'),'main',str(s['parent']),str(root/'main.log')],creationflags=sp.CREATE_NO_WINDOW)
    try:
        time.sleep(.65)
        args={lane:windows(clients[lane],lane) for lane in lanes}
        for lane in lanes:
            r=clients[lane].call('inspect',**args[lane])[0]
            print('fixture',lane,r['foreground'],r['width'],r['height'],flush=True)
            assert 410<=r['width']<=500 and 235<=r['height']<=330
        groups=groupids(s['session'])
        info=dict(mode=mode,session=s,cpuCount=os.cpu_count(),idle=idle(groups))
        mainHwnd=int(args['main']['window'].split(':')[1])
        if c.windll.user32.GetForegroundWindow()!=mainHwnd:
            sp.run(['pwsh','-NoProfile','-Command',f'(New-Object -ComObject WScript.Shell).AppActivate({main.pid})'],creationflags=sp.CREATE_NO_WINDOW)
        until=clock()+32
        while c.windll.user32.GetForegroundWindow()!=mainHwnd and clock()<until:
            time.sleep(.1)
        if c.windll.user32.GetForegroundWindow()!=mainHwnd:
            raise RuntimeError('Main input probe needs foreground focus')
        times={lane:[] for lane in lanes}
        failure=[]
        barrier=threading.Barrier(len(lanes))
        initial={lane:len(events(lane)) for lane in lanes}
        loops=40
        def play(lane):
            try:
                for i in range(loops):
                    steps=[dict(op='click',x=110 if i%2==0 else 320,y=155),dict(op='type',text='m' if lane=='main' else 'n'),dict(op='key',key='7' if lane=='main' else '8')]
                    barrier.wait(timeout=6)
                    t=clock()
                    result,dt,_=clients[lane].call('run',**args[lane],activate=True,steps=steps)
                    assert len(result['completed'])==3
                    times[lane].append(dict(t=t,ms=round(dt,3),local=result['elapsedMs']))
                    time.sleep(.035)
            except Exception as err:
                failure.append(lane+' '+str(err));barrier.abort()
        threads=[threading.Thread(target=play,args=(lane,)) for lane in lanes]
        samples=[snapshot(groups)]
        for t in threads:t.start()
        while any(t.is_alive() for t in threads):time.sleep(.05);samples.append(snapshot(groups))
        time.sleep(.25)
        print('errors',failure,flush=True)
        info.update(loaded=summarize(samples),samples=samples,counts={},latency={},run=times,errors=failure)
        for lane in lanes:
            rows=events(lane)[initial[lane]:]
            clicks=[r[2] for r in rows if r[1]=='click']
            keys=''.join(r[2] for r in rows if r[1]=='key')
            coords=sorted(set(clicks))
            expected=('m7' if lane=='main' else 'n8')*loops
            alternating=len(coords)==2 and len(clicks)==loops and all(x==clicks[i%2] for i,x in enumerate(clicks))
            delta=int(clicks[1].split(',')[0])-int(clicks[0].split(',')[0]) if alternating else 0
            record=dict(clicks=len(clicks),keys=len(keys),positions=coords,other=sum(r[1]=='other' for r in rows),blur=sum(r[1]=='blur' for r in rows),wrongCursor=sum(r[1]=='cursor' and r[2] not in coords for r in rows),textExact=keys==expected,alternating=alternating and delta==210)
            info['counts'][lane]=record
            if times[lane]:info['latency'][lane]=lat([v['ms'] for v in times[lane]])
        if len(lanes)==2:
            info['overlap']=sum(max(a['t'],b['t'])<min(a['t']+a['ms']/1000,b['t']+b['ms']/1000) for a,b in zip(times['main'],times['child']))
            info['separatePositions']=not set(info['counts']['main']['positions']).intersection(info['counts']['child']['positions'])
        (root/(mode+'.json')).write_text(json.dumps(info,indent=2,ensure_ascii=False),encoding='utf8')
        print({k:v for k,v in info.items() if k not in ['run','samples']},flush=True)
        for r in info['counts'].values():
            if failure or not r['textExact'] or not r['alternating'] or r['blur'] or r['wrongCursor'] or r['other']:
                raise RuntimeError('Probe did not pass. Review the event counts.')
        if len(lanes)==2 and (not info['separatePositions'] or info['overlap']!=loops):
            raise RuntimeError('Simultaneous input was not confirmed.')
    finally:
        if main.poll() is None:
            if 'args' in locals() and c.windll.user32.GetForegroundWindow()==int(args['main']['window'].split(':')[1]):
                c.windll.user32.SetCursorPos(oldpos.x,oldpos.y)
            main.terminate()
if __name__=='__main__':
 try:run()
 finally:
    for l in clients.values():l.close()
