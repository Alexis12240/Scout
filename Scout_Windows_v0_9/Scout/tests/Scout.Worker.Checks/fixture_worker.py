import os,json,sys,time
for line in sys.stdin:
 request=json.loads(line)
 policy=os.environ.get('SCOUT_DEVICE')
 if policy=='cancel':time.sleep(60)
 if policy=='eof':sys.exit(1)
 if policy=='json':print('not json',flush=True);continue
 reply=dict(ok=True,id=request['id'],model='google/embeddinggemma-2',revision='914f7f89142e33e77833254d9c9b90c3cef7303b',dimension=256,profile='fixture',device='cpu')
 if policy=='id':reply['id']='wrong'
 if policy=='error':reply.update(ok=False,error='synthetic failure')
 print(json.dumps(reply),flush=True)
