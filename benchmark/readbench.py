from test import *
import test
link=start('main')
try:
 s=check(link)
 test.parentId=s['parent']
 groups=groupids(s['session'])
 info=dict(state=s,startup=link.startup,cpuCount=os.cpu_count(),idle=idle(groups))
 timings=[]
 samples=[snapshot(groups)]
 for i in range(200):
    result,dt,_=link.call('windows',desktop='main',filter='SwiftDesk Input Probe | main')
    timings.append(round(dt,4))
    if i%10==0:samples.append(snapshot(groups))
 samples.append(snapshot(groups))
 info.update(active=summarize(samples),ms=timings,distribution=lat(timings))
 print({k:v for k,v in info.items() if k!='ms'})
 (root/'read.json').write_text(json.dumps(info,indent=2),encoding='utf8')
finally:link.close()
