"""Synthetic exact top-k pruning benchmark. Requires NumPy; no private data."""
import os
for key in ('OPENBLAS_NUM_THREADS','OMP_NUM_THREADS','MKL_NUM_THREADS'):
    os.environ[key]='1'
import numpy as np
import time, json, platform
N,D,K,C,Q=60181,256,10,128,40

def unit(a): return a/np.linalg.norm(a,axis=-1,keepdims=True)
def top(s,k=K): return np.argpartition(s,-k)[-k:]
def run(kind):
    rng=np.random.default_rng(20261203)
    centers=unit(rng.normal(size=(C,D)))
    labels=np.arange(N)%C
    if kind=='clustered':
        x=unit(centers[labels]+.035*rng.normal(size=(N,D)))
        q=unit(centers[rng.integers(C,size=Q)]+.035*rng.normal(size=(Q,D)))
    else:
        x=unit(rng.normal(size=(N,D))); q=unit(rng.normal(size=(Q,D)))
    # Synthetic known group labels; not a measured clustering algorithm.
    order=np.argsort(labels); x=np.ascontiguousarray(x[order]); labels=labels[order]
    groups=np.split(np.arange(N),np.flatnonzero(np.diff(labels))+1)
    c=np.stack([x[g].mean(0) for g in groups])
    rad=np.array([np.linalg.norm(x[g]-c[i],axis=1).max() for i,g in enumerate(groups)])
    scale=np.max(np.abs(x),axis=1)/127
    code=np.rint(x/scale[:,None]).astype(np.int8)
    recon=code.astype(np.float64)*scale[:,None]
    error=np.linalg.norm(x-recon,axis=1)
    stats={m:[] for m in ('flat','cluster_bound','quant_bound')}
    eps=1e-10
    for z in q:
        t=time.perf_counter(); scores=x@z; ref=top(scores)
        stats['flat'].append((time.perf_counter()-t,N,1.))
        t=time.perf_counter()
        ub=c@z+rad*np.linalg.norm(z)+eps
        best_ids=np.empty(0,dtype=int); best_scores=np.empty(0); visited=0
        for i in np.argsort(-ub):
            if len(best_scores)==K and ub[i]<best_scores.min(): break
            g=groups[i]; s=x[g]@z; visited+=len(g)
            ids=np.concatenate((best_ids,g)); vals=np.concatenate((best_scores,s))
            keep=top(vals,min(K,len(vals))); best_ids,best_scores=ids[keep],vals[keep]
        stats['cluster_bound'].append((time.perf_counter()-t,visited,len(set(best_ids)&set(ref))/K))
        # Dequantized floating point scan is a correctness prototype, NOT a fast INT8 kernel.
        t=time.perf_counter(); approx=recon@z
        bound=error*np.linalg.norm(z)+eps
        threshold=np.partition(approx-bound,-K)[-K]
        ids=np.flatnonzero(approx+bound>=threshold)
        result=ids[top(x[ids]@z)]
        stats['quant_bound'].append((time.perf_counter()-t,len(ids),len(set(result)&set(ref))/K))
    return {m:{'p50_ms':round(float(np.percentile(np.array(v)[:,0],50))*1000,3),'p95_ms':round(float(np.percentile(np.array(v)[:,0],95))*1000,3),'mean_exact_vectors':round(float(np.mean(np.array(v)[:,1])),1),'min_recall':float(np.min(np.array(v)[:,2]))} for m,v in stats.items()}
if __name__=='__main__':
    print(json.dumps({'config':{'N':N,'D':D,'K':K,'C':C,'Q':Q,'seed':20261203,'numpy':np.__version__,'platform':platform.platform(),'dtype':'float64','threads':1},'clustered':run('clustered'),'isotropic':run('isotropic')},indent=2))
