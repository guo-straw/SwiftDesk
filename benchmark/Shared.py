"""An explicit test on a local fixture in the installed Chrome profile. No input into other tabs."""
from pathlib import Path
import json,subprocess as sp,threading,http.server,sys,os,time,tomllib,uuid,tempfile,re,statistics
import client
folder=Path(sys.argv[1]).resolve()
folder.mkdir(exist_ok=True,parents=True)
key=uuid.uuid4().hex[:12]
title='SwiftDesk local '+key
def config(_):
    client.home=Path(tempfile.mkdtemp(dir=folder))
    raw=(Path(os.environ.get('CODEX_HOME',Path.home()/'.codex'))/'config.toml').read_bytes()
    block=re.search(rb'(?ms)^\[mcp_servers\.swiftdesk\]\r?\n.*?(?=^\[|\Z)',raw).group()
    cfg=tomllib.loads(block.decode())['mcp_servers']['swiftdesk']
    assert all(cfg['tools'][k]['approval_mode']=='prompt' for k in ['flow','run','web'])
    (client.home/'config.toml').write_bytes(block)
client.config=config
L=client.Link(1)
done=threading.Event()
class Local(http.server.BaseHTTPRequestHandler):
    def log_message(self,*args):pass
    def do_GET(self):
        if self.path=='/state':
            b=b'1' if done.is_set() else b'0'
        elif self.path=='/'+key:
            b=f'''<!doctype html><meta charset=utf-8><title>{title}</title>
            <h2>SwiftDesk 1.0 | Local acceptance</h2><input id="sample"><button id="go" onclick="document.querySelector('#result').textContent=document.querySelector('#sample').value">Check</button>
            <p id="result">Ready</p><script>setInterval(async()=>{{if(await (await fetch('/state')).text()==='1')window.close()}},250);setTimeout(()=>window.close(),30000)</script>'''.encode()
        else:return self.send_error(404)
        self.send_response(200)
        self.send_header('Content-Type','text/html; charset=utf-8')
        self.send_header('Cache-Control','no-store')
        self.send_header('Content-Length',str(len(b)))
        self.end_headers()
        self.wfile.write(b)
def verify(server):
    origin='http://127.0.0.1:'+str(server.server_port)
    url=origin+'/'+key
    launch=client.home/'start.html'
    launch.write_text(f'<title>{title}</title><meta http-equiv="refresh" content="1;url={url}">Connecting SwiftDesk locally...',encoding='utf8')
    chrome=Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe'
    sp.Popen([str(chrome),'--app='+launch.as_uri()])
    until=time.monotonic()+16
    while time.monotonic()<until:
        s=L.call('status')[0]
        shared=[p for p in s['shared'] if p['origin']==origin and p['browser']=='chrome' and title in p['title']]
        if len(shared)==1:break
        time.sleep(.2)
    else:raise RuntimeError(('no shared test page',bool(s['browserNotice']),len(s['shared'])))
    page=shared[0]
    elapsed=[]
    for i in range(12):
        value=key+'-'+str(i)
        steps=[dict(op='fill',selector='#sample',text=value),dict(op='click',selector='#go'),dict(op='read',selector='#result',text=value)]
        target=dict(page=page['page']) if i%2 else dict(browser='chrome')
        r,ms,_=L.call('flow',origin=origin,steps=steps,**target)
        assert r['route']=='shared' and r['completed'][-1]['text']==value
        elapsed.append(round(ms,3))
    report=dict(server=s['server']['version'],child=s['child']['session'],extension=page['extensionVersion'],n=len(elapsed),ms=elapsed,originP50=statistics.median(elapsed[::2]),pageP50=statistics.median(elapsed[1::2]),actions=3,approvals='prompt',verified=True)
    print('shared',report)
    (folder/'shared.json').write_text(json.dumps(report,indent=2))
try:
    with http.server.ThreadingHTTPServer(('127.0.0.1',0),Local) as server:
        threading.Thread(target=server.serve_forever,daemon=True).start()
        try:verify(server)
        finally:
            done.set()
            time.sleep(1.2)
            server.shutdown()
            print('fixture windows remaining',len(L.call('windows',browser='chrome',filter=title)[0]['windows']))
finally:L.close()
