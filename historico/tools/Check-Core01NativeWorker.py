import subprocess,json,struct,hashlib,zipfile,pathlib,time,concurrent.futures
r=pathlib.Path(__file__).resolve().parents[1]; runtime=r/'.evaluation/llama-b11671-vulkan'
def art(p,h):return {'Path':str(p),'Sha256':h}
with zipfile.ZipFile(r/'.evaluation/llama-b11671-bin-win-vulkan-x64.zip') as z:deps=[art(runtime/e.filename,hashlib.sha256(z.read(e)).hexdigest()) for e in z.infolist() if e.filename.endswith('.dll')]
o={'Projector':art(r/'.evaluation/mmproj-embeddinggemma-2-Q8_0.gguf','c4a8a52691ecef40618438928bdf9e68379b854e24166f292592353db0aab64f'),'ProjectorDevice':'none','Server':art(runtime/'llama-server.exe','684c38646d9db7caf1245114a93f575cc0fbc16b1b82d6375c9d9ea52142b1f2'),'Model':art(r/'.evaluation/embeddinggemma-2-Q8_0.gguf','2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135'),'Device':'none','RuntimeDependencies':deps,'NativeDimension':768,'ContextTokens':4096,'BatchTokens':4096,'Threads':4}
log=r/'.evaluation/core01-native-worker.log'
def run():
 with log.open('wb') as stderr:
  p=subprocess.Popen([str(r/'src/Scout.App/bin/Release/net10.0-windows10.0.19041.0/Scout.exe'),'--native-embedding-worker'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=stderr)
  def exchange(q):
   b=json.dumps(q).encode();p.stdin.write(struct.pack('<i',len(b))+b);p.stdin.flush();h=p.stdout.read(4)
   if len(h)!=4:raise RuntimeError('Worker exited '+str(p.poll())+'; '+log.read_text(errors='replace')[-1800:])
   return json.loads(p.stdout.read(struct.unpack('<i',h)[0]))
  try:
   t=time.monotonic();print('INIT',exchange({'Version':1,'Operation':'initialize','Options':o}),flush=True);print('STARTUP_SECONDS',round(time.monotonic()-t,3),flush=True)
   t=time.monotonic();v=exchange({'Version':1,'Operation':'text','Texts':['task: search result | query: archivos de audio y documentos de ingeniería']});print('RESPONSE',{'error':v.get('Error'),'dimension':len((v.get('Vectors') or [[]])[0]),'seconds':round(time.monotonic()-t,3)},flush=True);(r/'.evaluation/core01-native-vector.json').write_text(json.dumps(v));
   image=next((r/'src/Scout.App/Assets/Brand').glob('*.png')); import base64; t=time.monotonic(); m=exchange({'Version':1,'Operation':'media','Media':base64.b64encode(image.read_bytes()).decode()}); (r/'.evaluation/core01-native-image-vector.json').write_text(json.dumps(m)); print('IMAGE',{'error':m.get('Error'),'dimension':len((m.get('Vectors') or [[]])[0]),'seconds':round(time.monotonic()-t,3)},flush=True)
  finally:
   p.stdin.close()
   try:p.wait(timeout=10)
   except subprocess.TimeoutExpired:p.kill();p.wait()
if __name__=='__main__':run()
