# px.py <corrida>...: desfase visto en los cuadros que salieron por pantalla (DXGI)
import struct,sys,glob,bisect,numpy as np
from off import rows,blur
A_,B_=400,565
for d in sys.argv[1:]:
    b=np.memmap(d+'/present.txt.px',np.uint8,'r');n=8+57600;N=len(b)//n
    F=[(int(np.frombuffer(b[i*n:i*n+8].tobytes(),np.int64)[0]),i) for i in range(N)]
    for s in sorted(glob.glob(d+'/*.strip')):
        R=list(rows(s));ref=blur(R[0][4]);T=[r[0] for r in R];still,mov=[],[]
        for t,i in F:
            k=bisect.bisect_left(T,t)
            if k<=1 or k>=len(T):continue
            a,c=R[k-1],R[k]
            if a[3]!=0 or c[3]!=0 or c[0]-a[0]>4e5:continue
            L=(a[1]+c[1])//2;x0,x1=L+A_,L+B_
            if x0<95 or x1>1825:continue
            g=np.asarray(b[i*n+8:(i+1)*n]).reshape(30,1920).astype(float);best=(0,0)
            for y in range(30):
                v=blur(g[y,x0-10:x1+10])[10:-10];v=v-v.mean();sv=v.std()
                if sv<.4 or sv>.6*ref[x0:x1].std():continue
                for q in range(-60,61):
                    r=ref[x0+q:x1+q];r=r-r.mean();best=max(best,(float(r@v)/(np.linalg.norm(r)*np.linalg.norm(v)+1e-9),q))
            if best[0]>.85:(mov if k>9 else still).append((best[1],abs(c[1]-a[1])))
        m=np.array([o for o,_ in mov]);z=int(np.median([o for o,_ in still])) if still else 0
        print(s,'quieto',len(still),z,'| en movimiento',len(m),('mediana %.0f, |p95| %.0f, max %.0f, dentro de 1 px %.0f%%'%(np.median(m-z),np.percentile(abs(m-z),95),abs(m-z).max(),100*np.mean(abs(m-z)<=1))) if len(m) else '')
