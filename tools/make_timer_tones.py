"""Dibuja los cinco tonos del temporizador desde cero, sin grabaciones ajenas. Uso: python tools/make_timer_tones.py src/Scout.App/Assets/Tones"""
import os, sys, wave
import numpy as np
from scipy.signal import fftconvolve, butter, sosfilt
R=44100; rng=np.random.default_rng(7); out=sys.argv[1].rstrip('/')+'/'
hz=lambda n:440*2**((n-69)/12)
def lp(x,f,o=2):return sosfilt(butter(o,f,'low',fs=R,output='sos'),x)
def bp(x,a,b):return sosfilt(butter(2,[a,b],'band',fs=R,output='sos'),x)
def env(n,a,d):t=np.arange(n)/R;return (1-np.exp(-t/a))*np.exp(-t/d)
def bars(f,v,parts,knock,kd,kb):
    n=int(2.2*R);t=np.arange(n)/R;y=0
    for r,g,d in parts: y=y+g*np.sin(2*np.pi*f*r*t+rng.uniform(0,.3))*env(n,.0015,d)
    y=y+knock*bp(rng.standard_normal(n),*kb)*env(n,.0005,kd)
    return y*v
def kalimba(f,v):  # tine: strong fundamental, faint high tines, thumb leaving the metal
    return bars(f,v,[(1,1,.75),(1.003,.35,.9),(2,.10,.35),(5.8,.10,.09),(9.6,.03,.04)],.35,.012,(500,2600))
def marimba(f,v):  # tuned bar 1:4:10 over its tube
    d=.55*(262/f)**.5
    return bars(f,v,[(1,1,d),(.999,.3,d*1.5),(3.95,.20,.12),(9.9,.05,.035)],.5,.010,(180,1400))
def harp(f,v):
    n=int(2.6*R);p=R/f;N=int(p-.5);frac=p-.5-N;b=lp(np.tile(rng.uniform(-1,1,N),3),3200)[N:2*N];b-=b.mean()
    pos=max(1,int(N*.22));b=b-np.roll(b,pos)*.9
    y=np.zeros(n+N+2);y[:N]=b;c=(1-frac)/(1+frac);g=10**(-3/(f*(2.3 if f<600 else 1.7)));px=py=0
    for i in range(N,n):
        x=g*.5*(y[i-N]+(y[i-N-1] if i>N else 0));z=c*x+px-c*py;px=x;py=z;y[i]=z
    y=y[:n];y=lp(y,min(5200,f*9));y/=np.abs(y).max()
    return y*v*np.exp(-np.arange(n)/R/1.1)
def keys(f,v):  # electric piano: a tine heard through a soft, slowly closing brightness
    n=int(3*R);t=np.arange(n)/R;m=np.sin(2*np.pi*f*t)*(1.1*v+.15)*np.exp(-t/.5);bell=np.sin(2*np.pi*f*14*t)*.05*np.exp(-t/.05)
    trem=1+.05*np.sin(2*np.pi*4.6*t)
    return (np.sin(2*np.pi*f*t+m)+bell)*env(n,.004,1.0)*trem*v
def song(name,notes,ins,wet,sec):
    n=int(sec*R);dry=np.zeros(n)
    for at,note,v in notes:
        s=ins(hz(note),v);i=int(at*R);k=min(len(s),n-i);dry[i:i+k]+=s[:k]
    m=int(1.3*R);t=np.arange(m)/R;ch=[]
    for c in range(2):
        ir=lp(rng.standard_normal(m),4200)*np.exp(-t/.28);ir[:int(.012*R)]=0;ir/=np.sqrt((ir**2).sum())
        ch.append(dry+wet*fftconvolve(dry,ir)[:n])
    y=np.stack(ch,1);y=sosfilt(butter(2,70,'high',fs=R,output='sos'),y,axis=0)
    f=int(.35*R);y[-f:]*=np.linspace(1,0,f)[:,None]**2
    w=int(.4*R);p=np.convolve((y**2).mean(1),np.ones(w)/w,'valid').max()**.5
    y*=.125/p; pk=np.abs(y).max(); y=np.tanh(y/.85)*.85 if pk>.85 else y
    with wave.open(out+name+'.wav','wb') as o:
        o.setnchannels(2);o.setsampwidth(2);o.setframerate(R);o.writeframes((np.clip(y,-1,1)*32767).astype('<i2').tobytes())
    S=np.abs(np.fft.rfft(y.mean(1)));F=np.fft.rfftfreq(n,1/R);print(name,'peak %.2f'%np.abs(y).max(),'centro %d Hz'%((S**2*F).sum()/(S**2).sum()),'final %.4f'%np.abs(y[-50:]).max(),os.path.getsize(out+name+'.wav')//1024,'KB')
wood=lambda f,v:np.concatenate([(lambda t:v*sum(g*np.where(t<.012,t/.012,np.exp(-(t-.012)*np.log(g/.0001)/.488))*np.sin(2*np.pi*f*r*t) for r,g in((1,.5),(4,.07))))(np.arange(int(.5*R))/R)])
def plain(name,notes,sec):
    song(name,notes,wood,0,sec)
plain('wood',[(0,72,1),(.15,76,1),(.30,79,1),(.45,84,1)],1.2)
song('marimba',[(0,60,.9),(0,67,.6),(.20,72,.75),(.40,76,.8),(.60,79,.85),(.95,76,.6),(1.15,84,.9),(1.15,72,.55)],marimba,.22,2.9)
song('kalimba',[(0,67,.9),(.22,74,.7),(.44,71,.75),(.66,79,.9),(1.10,76,.6),(1.32,74,.7),(1.32,67,.5)],kalimba,.26,3.0)
song('harp',[(0,60,.7),(.11,64,.65),(.22,67,.7),(.33,71,.7),(.44,74,.75),(.55,79,.9),(1.15,76,.6),(1.15,60,.55)],harp,.28,3.2)
song('keys',[(0,53,.55),(.02,60,.5),(.04,64,.5),(.06,69,.6),(.62,72,.55),(.86,76,.7),(1.30,55,.45),(1.32,62,.45),(1.34,71,.5),(1.36,74,.55)],keys,.24,3.6)
