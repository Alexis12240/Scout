const {chromium}=require('playwright'),fs=require('fs');fs.mkdirSync('out',{recursive:true});
const UA='Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36 Edg/142.0.0.0';
const P={spotify:['https://open.spotify.com/',800,[480,340],[530,480]],apple:['https://music.apple.com/mx/new',0,[290,340],[370,440]],youtube:['https://music.youtube.com/',0,[290,340],[370,440]],whatsapp:['https://web.whatsapp.com/',580,[350,340],[490,480]],google:['https://calendar.google.com/',0,[290,340],[370,440]],outlook:['https://outlook.live.com/calendar/',0,[290,340],[370,440]]};
const D={spotify:'open.spotify.com',apple:'music.apple.com',youtube:'music.youtube.com',whatsapp:'web.whatsapp.com',google:'calendar.google.com',outlook:'outlook.live.com'};
(async()=>{const b=await chromium.launch({channel:'chrome'});
for(const [n,d] of Object.entries(D)){try{const r=await fetch(`https://www.google.com/s2/favicons?domain=${d}&sz=64`);fs.writeFileSync(`out/${n}-icon.png`,Buffer.from(await r.arrayBuffer()));}catch(e){console.log(n,String(e));}}
await Promise.all(Object.entries(P).map(async([n,[u,need,a,m]])=>{for(const [k,[w,h]] of [['chica',a],['normal',m],['ancha',[870,520]]]){const z=need?Math.max(.6,Math.min(1,w/need)):1;
 const c=await b.newContext({userAgent:UA,locale:'es-MX',viewport:{width:Math.round(w/z),height:Math.round(h/z)},deviceScaleFactor:1.5*z}),p=await c.newPage();
 try{await p.goto(u,{waitUntil:'domcontentloaded',timeout:40000});await p.waitForTimeout(13000);console.log('IMG',n,k,p.url().slice(0,90),await p.evaluate(()=>[innerWidth,document.documentElement.scrollWidth]));await p.screenshot({path:`out/${n}-${k}.png`});}catch(e){console.log('IMG',n,k,String(e).slice(0,120));}
 await c.close();}}));await b.close();})();
