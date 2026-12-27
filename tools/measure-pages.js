const {chromium}=require('playwright'),fs=require('fs');
fs.mkdirSync('out',{recursive:true});
const UA='Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36 Edg/142.0.0.0';
const pages={
 whatsapp:'https://web.whatsapp.com/',apple:'https://music.apple.com/us/new','apple-search':'https://music.apple.com/us/search?term=love',
 spotify:'https://open.spotify.com/','spotify-search':'https://open.spotify.com/search/love',youtube:'https://music.youtube.com/','youtube-search':'https://music.youtube.com/search?q=love',
 calendar:'https://calendar.google.com/',outlook:'https://outlook.live.com/calendar/',
 'spotify-embed':'https://open.spotify.com/embed/album/4aawyAB9vmqN3uQ7FjRGTy','apple-embed':'https://embed.music.apple.com/us/album/1440857781'};
const look=()=>{
 const w=innerWidth,out=[];let right=0;
 for(const e of document.querySelectorAll('body *')){const r=e.getBoundingClientRect(),s=getComputedStyle(e);if(r.width<2||r.height<2||s.visibility=='hidden'||r.top>innerHeight||r.bottom<0)continue;
  if(r.right>w+4&&r.left<w&&r.width>w*0.5)out.push(e.tagName+'#'+e.id+'.'+String(e.className.baseVal??e.className).slice(0,50)+' w'+Math.round(r.width)+' minw='+s.minWidth);}
 let css=[];const walk=(rules,m)=>{for(const r of rules){if(r.cssRules&&r.conditionText!==undefined)walk(r.cssRules,r.conditionText);else if(r.style){const v=r.style.minWidth;if(/^\d+px$/.test(v)&&parseInt(v)>=380&&parseInt(v)<1400)css.push((m?'@'+m+' ':'')+r.selectorText.slice(0,90)+' {'+v+'}');}}};
 const media={};for(const s of document.styleSheets){try{walk(s.cssRules,'');for(const r of s.cssRules)if(r.media)media[r.conditionText]=(media[r.conditionText]||0)+1;}catch{}}
 const scrollers=[...document.querySelectorAll('*')].filter(e=>e.scrollWidth>e.clientWidth+20&&e.clientWidth>w*0.6&&/auto|scroll/.test(getComputedStyle(e).overflowX)).slice(0,6).map(e=>e.tagName+'.'+String(e.className).slice(0,40)+' '+e.clientWidth+'/'+e.scrollWidth);
 const blank=[...document.querySelectorAll('a[target=_blank]')].map(a=>a.href).slice(0,25);
 return {w,doc:document.documentElement.scrollWidth,body:document.body.scrollWidth,wide:out.slice(0,8),scrollers,css:[...new Set(css)].slice(0,40),media:Object.keys(media).filter(k=>/width/.test(k)).slice(0,60),blank,title:document.title,url:location.href};
};
(async()=>{
 const b=await chromium.launch({channel:'chrome'});const all={};
 for(const [name,url] of Object.entries(pages)){
  const c=await b.newContext({userAgent:UA,locale:'es-MX',viewport:{width:370,height:440},deviceScaleFactor:1});const p=await c.newPage();
  try{await p.goto(url,{waitUntil:'domcontentloaded',timeout:45000});}catch(e){console.log(name,String(e).slice(0,150));}
  await p.waitForTimeout(12000);
  for(const [w,h] of [[370,440],[500,600],[640,760],[800,950],[1000,900]]){
   await p.setViewportSize({width:w,height:h});await p.waitForTimeout(2500);
   try{const r=await p.evaluate(look);(all[name]??={})[w]=r;console.log(name,w,'doc',r.doc,'body',r.body,'wide',r.wide.length,r.wide[0]||'',JSON.stringify(r.scrollers));await p.screenshot({path:`out/${name}-${w}.png`});}catch(e){console.log(name,w,String(e).slice(0,150));}
  }
  await c.close();
 }
 fs.writeFileSync('out/all.json',JSON.stringify(all,null,1));await b.close();
})();
