import json,collections,sys
for name in sys.argv[1:]:
    A=[json.loads(l) for l in open(f'out/{name}/hook.jsonl') if '"action":"drag' in l]
    R=[l.replace('﻿','').split() for l in open(f'{name}-gpu.txt',encoding='utf-8')]
    print(name,'muestras',len(R))
    for j in A:
        q=j['freq']/1000;fr=[x for x in j['frames'] if x>=j['t0']]
        c=collections.defaultdict(list);ts=set()
        for r in R:
            t=int(r[0])
            if j['t0']+900*q<t<j['t1']+100*q:c[r[1]+' '+r[3][-5:]].append(float(r[4]));ts.add(t)
        print('  ',j['action'],'fps %.0f'%(1000*q/((fr[-1]-fr[0])/(len(fr)-1))),{k:round(sum(x)/len(ts)) for k,x in c.items()})
