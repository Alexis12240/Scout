# modsum.py <prefijo>: cuadros por segundo por modo; descarta las pasadas donde no corrio el modo pedido
import sys,glob,json,re,statistics as st,collections
N=dict(A='actual',B='solo dibujar',C='solo mover',D='sin contenido del panel',E='sin aviso',F='ventana fija')
g=collections.defaultdict(list)
for f in sorted(glob.glob(f'out/{sys.argv[1]}?-*')):
    v=re.search(r'(.)-\d+$',f)[1];cur={}
    pr=[int(l.split()[0]) for l in open(f+'/present.txt')]
    for l in open(f+'/hook.jsonl',encoding='utf-8'):
        try:j=json.loads(l)
        except ValueError:continue
        for k in('dragMoveMs','dragDrawMs','dragWideMs'):
            if k in j:cur[k]=j[k]
        if 'modo' in j:cur['modo']=j
        if j.get('action') in('drag','drag-panel'):
            m=cur.get('modo',{})
            if m.get('modo')!=v or not m.get('tamanoIgual'):print('descartada',f,j['action'],m);continue
            q=j['freq']/1000;fr=[x for x in j['frames'] if x>=j['t0']];iv=sorted((b-a)/q for a,b in zip(fr,fr[1:]))
            ps=[p for p in pr if j['t0']<=p<=j['t1']]
            md=lambda k:st.median(cur[k]) if cur.get(k) else 0
            g[j['action'],v].append((1000/st.mean(iv),len(ps)/((j['t1']-j['t0'])/q/1000),iv[int(.95*len(iv))],iv[-1],md('dragMoveMs'),md('dragDrawMs'),max(cur.get('dragWideMs') or [0])))
print(f"{'':10} {'modo':26} n  cps  en pantalla  p95  max  mover  dibujar  cambio de tamano (ms)")
for (a,v),r in sorted(g.items()):
    m=[st.median(c) for c in zip(*r)];print(f"{'barra' if a=='drag' else 'panel':10} {v+' '+N[v]:26} {len(r)}  {m[0]:4.0f} {m[1]:8.0f} {m[2]:8.1f} {m[3]:5.1f} {m[4]:6.2f} {m[5]:7.2f} {m[6]:8.1f}   ",[round(x[0]) for x in r])
