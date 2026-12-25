# salto.py <corrida>...: compara cada cuadro que salio por pantalla con el de reposo, admitiendo solo el recorrido pedido (0-12 px)
import sys,json,numpy as np
for d in sys.argv[1:]:
    b=np.memmap(d+'/present.txt.px',np.uint8,'r');n=8+57600;N=len(b)//n
    T=np.array([int(np.frombuffer(b[i*n:i*n+8].tobytes(),np.int64)[0]) for i in range(N)]);G=lambda i:np.asarray(b[i*n+8:(i+1)*n]).reshape(30,1920).astype(float)
    for l in open(d+'/hook.jsonl',encoding='utf-8'):
        try:j=json.loads(l)
        except ValueError:continue
        if 'salto' not in j:continue
        q=j['freq']/1000;before=[i for i in range(N) if T[i]<j['coger']]
        if not before:print(d,'sin imagen de reposo');continue
        L,_,R,_=j['antes'];x0,x1=max(20,L+30),min(1900,R-30);ref=G(before[-1])[:,x0:x1];o=[]
        for i in range(N):
            if not j['coger']<=T[i]<=j['fin']:continue
            g=G(i);e=[np.abs(g[:,x0+s:x1+s]-ref).mean() for s in range(-4,17)];s=int(np.argmin(e))-4
            o.append(((T[i]-j['coger'])/q,s,min(e),T[i]>j['soltar']))
        dx=j['despues'][0]-j['antes'][0];back=sum(1 for a,c in zip(o,o[1:]) if c[1]<a[1]-1)
        w=max(o,key=lambda x:x[2]) if o else (0,0,0,0)
        print(f"{d} {j['modo']} cuadros {len(o)} | recorrido {dx} px | retrocesos {back} | peor diferencia {w[2]:.1f} a los {w[0]:.0f} ms ({'al soltar' if w[3] else 'al coger'}) | ventana durante {j['durante'][2]-j['durante'][0]}x{j['durante'][3]-j['durante'][1]} {j['motivo']}")
