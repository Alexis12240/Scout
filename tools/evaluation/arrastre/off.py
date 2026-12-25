# off.py <archivo.strip>...: desfase horizontal (px) entre el cristal y lo que hay detras
import struct,sys,numpy as np
def rows(f):
    b=open(f,'rb').read();n=20+7680
    for i in range(0,len(b)-n+1,n):
        t,L,R,a=struct.unpack_from('<qiii',b,i);p=np.frombuffer(b,np.uint8,7680,i+20).reshape(1920,4).astype(float)
        yield t,L,R,a,p[:,:3]@[.114,.587,.299]
def blur(v,k=9):return np.convolve(v,np.ones(k)/k,'same')
def shift(ref,row,L,a=330,b=560,m=90):
    x0,x1=L+a,L+b
    if x0-m<0 or x1+m>1920:return None
    y=blur(row)[x0:x1];y=y-y.mean();best=[]
    for s in range(-m,m+1):
        r=ref[x0+s:x1+s];r=r-r.mean();best.append((float(r@y)/(np.linalg.norm(r)*np.linalg.norm(y)+1e-9),s))
    c,s=max(best);r=ref[x0+s:x1+s];return s,c,float(np.std(y)/(np.std(r)+1e-9))
def report(f):
    A=list(rows(f));ref=blur(A[0][4]);S=[shift(ref,x[4],x[1]) for x in A[1:]]
    st=[s for s,x in zip(S[:8],A[1:9]) if s and x[3]==0];mv=[(s,x) for s,x in zip(S[8:],A[9:]) if s]
    ok=[(s[0],s[1],s[2]) for s,x in mv if x[3]==0 and s[1]>.8]
    base=np.median([s[0] for s in st]) if st else 0
    d=[o[0]-base for o in ok]
    print(f,'quieto',[s[0] for s in st],'ganancia %.2f'%np.median([o[2] for o in ok]) if ok else '-','| cuadros validos',len(ok),'de',len(mv),'|',('desfase mediana %.0f p95 %.0f max %.0f; a 0 px %.0f%%'%(np.median(d),np.percentile(np.abs(d),95),np.max(np.abs(d)),100*np.mean(np.array(d)==0))) if d else 'sin datos')
if __name__=='__main__':
    if sys.argv[1:]==['prueba']:
        g=np.random.default_rng(1);bg=np.repeat(g.integers(0,256,200),g.integers(14,54,200))[:1920].astype(float)
        with open('prueba.strip','wb') as f:
            def put(L,off,a,bare=False):
                v=bg.copy()
                if not bare:v[L:L+750]=60+.35*np.roll(blur(bg,15),-off)[L:L+750]
                p=np.zeros((1920,4),np.uint8);p[:,:3]=np.clip(v,0,255)[:,None];f.write(struct.pack('<qiii',0,L,L+750,a)+p.tobytes())
            put(585,0,17,True)
            for i in range(8):put(585,0,0)
            for i in range(40):put(500+4*i,[0,0,7,-12][i%4],0)
        report('prueba.strip')
    else:
        for f in sys.argv[1:]:report(f)
