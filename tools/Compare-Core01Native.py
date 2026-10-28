import subprocess,socket,json,urllib.request,time,pathlib,math,base64
r=pathlib.Path(r'C:\Work\active\Scout\Scout-dev'); rt=r/'.evaluation/llama-b11671-vulkan'
s=socket.socket();s.bind(('127.0.0.1',0));port=s.getsockname()[1];s.close();url='http://127.0.0.1:'+str(port)
log=(r/'.evaluation/core01-equivalence-server.log').open('wb')
args=[str(rt/'llama-server.exe'),'-m',str(r/'.evaluation/embeddinggemma-2-Q8_0.gguf'),'--mmproj',str(r/'.evaluation/mmproj-embeddinggemma-2-Q8_0.gguf'),'--no-mmproj-offload','--host','127.0.0.1','--port',str(port),'--embeddings','--no-webui','--device','none','-ngl','0','--pooling','mean','-c','4096','-b','4096','-ub','4096','-np','1','--threads','4','--image-min-tokens','70','--image-max-tokens','280']
p=subprocess.Popen(args,stdout=log,stderr=log,env={**__import__('os').environ,'LLAMA_MEDIA_MARKER':'<__media__>'})
def post(path,data):return json.load(urllib.request.urlopen(urllib.request.Request(url+path,data=json.dumps(data).encode(),headers={'Content-Type':'application/json'}),timeout=120))
try:
 for i in range(120):
  try:
   if json.load(urllib.request.urlopen(url+'/health',timeout=1)).get('status')=='ok':break
  except Exception:time.sleep(.5)
 q='task: search result | query: archivos de audio y documentos de ingeniería'
 v=post('/v1/embeddings',{'input':[q]})['data'][0]['embedding'][:256];norm=math.sqrt(sum(x*x for x in v));v=[x/norm for x in v];native=json.loads((r/'.evaluation/core01-native-vector.json').read_text())['Vectors'][0]
 print('TEXT_EQUIVALENCE',{'cosine':sum(x*y for x,y in zip(v,native)),'max_absolute_error':max(abs(x-y) for x,y in zip(v,native))},flush=True)
 image=next((r/'src/Scout.App/Assets/Brand').glob('*.png'));m=post('/embedding',{'content':{'prompt_string':'<__media__>','multimodal_data':[base64.b64encode(image.read_bytes()).decode()]}});(r/'.evaluation/core01-server-image-vector.json').write_text(json.dumps(m));print('IMAGE_SERVER_DIMENSION',len(m[0]['embedding'][0]),flush=True)
finally:p.terminate();p.wait(timeout=15);log.close()
