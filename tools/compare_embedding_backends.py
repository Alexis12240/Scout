"""Isolated FP32/PyTorch vs Q8/llama.cpp retrieval fixture. No Scout DB access."""
import argparse
import importlib.util
import json
import math
import os
from pathlib import Path
import socket
import statistics
import subprocess
import sys
import time
import urllib.error
import urllib.request

ROOT=Path(__file__).resolve().parents[1]
EVAL=ROOT/".evaluation"
DOCUMENTS=[
    ("Vivienda", "Muros de mampostería, ventanas, puertas y cotas del plano de una vivienda residencial."),
    ("Cultivo", "Control de temperatura, pH y nutrientes en un cultivo hidropónico con riego automático."),
    ("Firmware", "Firmware ESP32: reconexión MQTT, puerto serie y sensores de humedad con Arduino."),
    ("GPU", "Configuración CUDA de una tarjeta NVIDIA para acelerar embeddings y gestionar memoria VRAM."),
    ("Presupuesto", "Presupuesto de obra con costos de materiales, mano de obra, cantidades y facturas."),
    ("Recetas", "Receta de pan: harina, levadura, agua, amasado y temperatura de horneado."),
    ("Música", "Lista de canciones, artistas, álbumes y reproducción de música en una biblioteca local."),
    ("Red", "Diagnóstico de red Wi-Fi con DNS, router, conectividad y pérdida de paquetes.")]
QUERIES=[("¿Dónde está el plano con los muros y ventanas de la casa?",0),("Buscar el código del microcontrolador que reconecta MQTT",2),("Cómo usar la tarjeta NVIDIA para calcular embeddings",3),("Costos de materiales para construir la vivienda",4)]
TEXTS=[("title: "+title+" | text: "+(text+" ")*40)[:3000] for title,text in DOCUMENTS]

def normalize(vector):
    if len(vector)<256:raise ValueError("El backend no produce al menos 256 dimensiones")
    vector=vector[:256]
    if not all(math.isfinite(x) for x in vector):raise ValueError("Vector no finito")
    norm=math.sqrt(sum(x*x for x in vector))
    if norm==0:raise ValueError("Vector nulo")
    return [x/norm for x in vector]

def results(vectors,queries):
    rows=[]
    for (text,expected),query in zip(QUERIES,queries):
        ranked=sorted(range(len(vectors)),key=lambda i:sum(a*b for a,b in zip(vectors[i],query)),reverse=True)
        rows.append({"query":text,"expected":DOCUMENTS[expected][0],"top1":DOCUMENTS[ranked[0]][0],"correct":ranked[0]==expected,"ranking":[DOCUMENTS[i][0] for i in ranked]})
    return rows

def torch_fixture():
    os.environ.update(SCOUT_DEVICE="cuda",SCOUT_THREADS="4",SCOUT_PERFORMANCE="standard",HF_HUB_OFFLINE="1",TOKENIZERS_PARALLELISM="false")
    spec=importlib.util.spec_from_file_location("worker",ROOT/"semantic"/"embedding_worker.py")
    worker=importlib.util.module_from_spec(spec);spec.loader.exec_module(worker)
    worker.dispatch({"op":"embed","texts":[TEXTS[0]],"kind":"document"})
    sample=worker.dispatch({"op":"embed","texts":TEXTS,"kind":"document"})
    queries=[];latencies=[]
    for text,_ in QUERIES:
        start=time.perf_counter();reply=worker.dispatch({"op":"embed","texts":[text],"kind":"query"});latencies.append((time.perf_counter()-start)*1000);queries.extend(reply["vectors"])
    report={"backend":"pytorch-fp32","profile":worker.PROFILE,"device":sample["gpu_name"],"documents_per_second":8000/sample["encode_ms"],"query_median_ms":statistics.median(latencies),"peak_reserved_mb":sample["gpu_peak_mb"],"results":results(sample["vectors"],queries)}
    (EVAL/"torch-fixture.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")

def main():
    parser=argparse.ArgumentParser();parser.add_argument("--torch-child",action="store_true");parser.add_argument("--device",default="Vulkan1");args=parser.parse_args()
    EVAL.mkdir(exist_ok=True)
    if args.torch_child:torch_fixture();return
    print("Evaluating current FP32 backend on synthetic documents",flush=True)
    with (EVAL/"torch-fixture.log").open("w",encoding="utf-8") as log:
        subprocess.run([sys.executable,__file__,"--torch-child"],stdout=log,stderr=subprocess.STDOUT,check=True,timeout=240,creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
    # The child has exited and released CUDA before loading the other backend.
    with socket.socket() as sock:sock.bind(("127.0.0.1",0));port=sock.getsockname()[1]
    base=f"http://127.0.0.1:{port}"
    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}))
    def request(path,payload=None):
        body=None if payload is None else json.dumps(payload).encode()
        req=urllib.request.Request(base+path,data=body,headers={"Content-Type":"application/json"})
        with opener.open(req,timeout=90) as response:return json.load(response)
    def embed(texts):
        reply=request("/v1/embeddings",{"input":texts,"encoding_format":"float"})
        rows=sorted(reply["data"],key=lambda row:row["index"])
        if len(rows)!=len(texts):raise ValueError("Respuesta incompleta")
        return [normalize(row["embedding"]) for row in rows]
    server=EVAL/"llama-b11671-vulkan"/"llama-server.exe";model=EVAL/"embeddinggemma-2-Q8_0.gguf"
    command=[str(server),"-m",str(model),"--host","127.0.0.1","--port",str(port),"--embeddings","--no-webui","--device",args.device,"-ngl","99","-c","4096","-b","4096","-ub","4096","-np","1"]
    with (EVAL/"llama-fixture.log").open("w",encoding="utf-8") as log:
        process=subprocess.Popen(command,stdout=log,stderr=subprocess.STDOUT,creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
        try:
            print("Loading Q8 native backend on "+args.device,flush=True)
            deadline=time.monotonic()+90
            while True:
                if process.poll() is not None:raise RuntimeError("llama-server terminó; revisar .evaluation/llama-fixture.log")
                try:
                    if request("/health").get("status")=="ok":break
                except (urllib.error.URLError,TimeoutError):pass
                if time.monotonic()>deadline:raise TimeoutError("El backend nativo no respondió a /health")
                time.sleep(.25)
            embed([TEXTS[0]])
            start=time.perf_counter();vectors=embed(TEXTS);elapsed=time.perf_counter()-start
            queries=[];latencies=[]
            for text,_ in QUERIES:
                start=time.perf_counter();queries.extend(embed(["task: search result | query: "+text]));latencies.append((time.perf_counter()-start)*1000)
            native={"backend":"llama.cpp-b11671-vulkan-q8","profile":"gguf-sha256:2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135|first256-l2|text|v1","device":args.device,"documents_per_second":8/elapsed,"query_median_ms":statistics.median(latencies),"results":results(vectors,queries)}
            report={"fixture":"Eight synthetic documents, four queries; one warmed batch per backend. Not representative quality or end-to-end indexing validation. Profiles are separate; vectors were never mixed.","current":json.loads((EVAL/"torch-fixture.json").read_text(encoding="utf-8")),"native":native}
            output=ROOT/"candidates"/"comparison-backends.json";output.parent.mkdir(exist_ok=True);output.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8");print(json.dumps(report,ensure_ascii=False,indent=2),flush=True)
        finally:
            process.terminate()
            try:process.wait(timeout=10)
            except subprocess.TimeoutExpired:process.kill();process.wait()

if __name__=="__main__":main()
