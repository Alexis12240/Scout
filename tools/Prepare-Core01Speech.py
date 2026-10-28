import urllib.request,pathlib,hashlib,zipfile,json
r=pathlib.Path(__file__).resolve().parent.parent; out=r/'.evaluation/speech';out.mkdir(parents=True,exist_ok=True)
items=[('whisper-b5454.zip','https://github.com/ggml-org/whisper.cpp/releases/download/b5454/whisper-bin-x64.zip','6ba69e3482d7826214f90a6a9c84ca07782aec1e1d0c6a7c30c994fd5d816ccb'),('ggml-base.bin','https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-base.bin','60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe')]
for name,url,sha in items:
 target=out/name
 if not target.exists():
  print('DOWNLOAD',name,flush=True); temp=target.with_suffix('.partial')
  with urllib.request.urlopen(urllib.request.Request(url,headers={'User-Agent':'Scout-development'}),timeout=60) as response,temp.open('wb') as f:
   while chunk:=response.read(1024*1024):f.write(chunk)
  if hashlib.file_digest(temp.open('rb'),'sha256').hexdigest()!=sha:raise ValueError('SHA mismatch '+name)
  temp.replace(target)
 elif hashlib.file_digest(target.open('rb'),'sha256').hexdigest()!=sha:raise ValueError('Existing SHA mismatch')
 print('VERIFIED',name,target.stat().st_size,flush=True)
with zipfile.ZipFile(out/items[0][0]) as z:
 for entry in z.infolist():
  if not entry.is_dir() and (entry.filename.lower().endswith(('.dll','.exe','.txt')) or 'license' in entry.filename.lower()):
   path=out/pathlib.PurePosixPath(entry.filename).name
   data=z.read(entry)
   if not path.exists():path.write_bytes(data)
   elif hashlib.sha256(path.read_bytes()).digest()!=hashlib.sha256(data).digest():raise ValueError('Runtime drift: '+path.name)
def artifact(path,build):
 with path.open('rb') as stream:sha=hashlib.file_digest(stream,'sha256').hexdigest()
 return dict(Path=str(path),Sha256=sha,Build=build,License='MIT')
manifest=dict(Whisper=artifact(out/'whisper-cli.exe','whisper.cpp b5454'),Model=artifact(out/'ggml-base.bin','whisper.cpp model 0b364b566045a405be7225ee1e415a073e04da77'),Dependencies={p.name:artifact(p,'whisper.cpp b5454')['Sha256'] for p in sorted(out.glob('*.dll'))})
license_path=out/'LICENSE-whisper.cpp.txt'
if not license_path.exists():
 with urllib.request.urlopen('https://raw.githubusercontent.com/ggml-org/whisper.cpp/b5454/LICENSE',timeout=30) as response:license_path.write_bytes(response.read(65536))
(r/'.evaluation/speech-tools.json').write_text(json.dumps(manifest,indent=2),encoding='utf-8')
print('RUNTIME', [x.name for x in out.glob('*.exe')],flush=True)
