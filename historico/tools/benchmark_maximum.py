"""Offline GPU comparison on synthetic texts; never opens Scout's databases."""
import importlib.util
import json
import math
import os
from pathlib import Path
import time

os.environ.update(SCOUT_DEVICE="cuda",SCOUT_THREADS="4",HF_HUB_OFFLINE="1",HF_HUB_DISABLE_TELEMETRY="1",TOKENIZERS_PARALLELISM="false")
root=Path(__file__).resolve().parents[1]
spec=importlib.util.spec_from_file_location("worker",root/"semantic"/"embedding_worker.py")
worker=importlib.util.module_from_spec(spec);spec.loader.exec_module(worker)
texts=[("title: Prueba local | text: "+("Documento de arquitectura con muros, ventanas, materiales y cotas. "*(42+i)))[:3030] for i in range(8)]
worker.dispatch({"op":"embed","texts":[texts[0]],"kind":"document"})
standard=worker.dispatch({"op":"embed","texts":texts,"kind":"document"})
os.environ["SCOUT_PERFORMANCE"]="maximum"
start=time.perf_counter()
calibration=worker.dispatch({"op":"embed","texts":texts,"kind":"document"})
calibration_seconds=time.perf_counter()-start
maximum=worker.dispatch({"op":"embed","texts":texts,"kind":"document"})
cosines=[sum(a*b for a,b in zip(old,new))/(math.sqrt(sum(v*v for v in old))*math.sqrt(sum(v*v for v in new))) for old,new in zip(standard["vectors"],maximum["vectors"])]
if min(cosines)<0.9999:raise RuntimeError("El cambio de lote produjo una diferencia inesperada de vectores")
report={"gpu":maximum["gpu_name"],"profile":maximum["profile"],"texts":len(texts),"characters":[len(t) for t in texts],"standard_fragments_per_second":8000/standard["encode_ms"],"maximum_fragments_per_second":8000/maximum["encode_ms"],"maximum_microbatch":maximum["batch_size"],"calibration_seconds":calibration_seconds,"tuning":maximum["tuning"],"peak_reserved_mb":maximum["gpu_peak_mb"],"minimum_cosine_vs_standard":min(cosines),"scope":"Synthetic text only; one warm request per mode. Not an end-to-end indexing benchmark."}
output=root/"candidates"/"benchmark-maximum.json";output.parent.mkdir(parents=True,exist_ok=True);output.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")
print(json.dumps(report,ensure_ascii=False,indent=2),flush=True)
