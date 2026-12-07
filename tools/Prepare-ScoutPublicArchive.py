"""Package verified binaries only; never walk a source checkout or user profile."""
import argparse, hashlib, json, zipfile
from pathlib import Path

def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream,"sha256").hexdigest()

def prepare(build, output):
    build=build.resolve();output=output.resolve()
    if output.exists(): raise ValueError("Use a new archive path")
    payload=build/"payload";setup=build/"setup"
    manifest=json.loads((payload/"scout-package.json").read_text(encoding="utf-8-sig"))
    expected={entry["Path"].replace("\\","/"):entry for entry in manifest["Files"]}
    actual={p.relative_to(payload).as_posix():p for p in payload.rglob("*") if p.is_file()}
    if set(actual)!=set(expected)|{"scout-package.json"}: raise ValueError("Payload has missing or unlisted files")
    entries={"payload/"+name:path for name,path in actual.items()}
    for name,entry in expected.items():
        path=actual[name]
        if path.stat().st_size!=entry["Length"] or digest(path).upper()!=entry["Sha256"].upper(): raise ValueError("Payload changed: "+name)
    for path in setup.rglob("*"):
        if path.is_file(): entries[path.relative_to(setup).as_posix()]=path
    if "Scout.Setup.exe" not in entries: raise ValueError("Missing installer")
    for name,path in entries.items():
        if path.is_symlink() or path.suffix.lower() in {".pdb",".pfx",".pem",".key",".sqlite",".db",".py",".cs",".csproj"}: raise ValueError("Non-distribution file: "+name)
        if path.suffix.lower() in {".json",".txt",".md",".xml",".config"} and path.stat().st_size<1024*1024:
            text=path.read_text(encoding="utf-8-sig",errors="replace").lower()
            home=str(Path.home()).lower()
            repo=str(Path(__file__).resolve().parents[1]).lower()
            markers={home,home.replace("\\","/"),repo,repo.replace("\\","/"),"github_pat_","ghp_"}-{"","/"}
            if any(marker in text for marker in markers): raise ValueError("Private path or credential marker: "+name)
    output.parent.mkdir(parents=True,exist_ok=True)
    with zipfile.ZipFile(output,"x",compression=zipfile.ZIP_DEFLATED,compresslevel=6) as archive:
        for name,path in sorted(entries.items()): archive.write(path,name)
        archive.writestr("LEEME.txt","Scout Windows x64 - "+manifest["Version"]+"\nExtrae TODO el ZIP y abre Scout.Setup.exe.\nInstala o repara conservando indices y preferencias.\nVersion preliminar sin firma Authenticode: Windows puede mostrar una advertencia.\nLos metadatos de actualizacion y hashes estan firmados RSA-PSS.\nLa preparacion integrada de NTFS/teclado puede solicitar UAC.\nLicencias y avisos: payload/licenses y runtime/pdf.\n")
    if output.stat().st_size>=2*1024**3: raise ValueError("Archive exceeds GitHub asset size limit")
    with zipfile.ZipFile(output) as archive:
        failure=archive.testzip()
        if failure: raise ValueError("Archive CRC failure: "+failure)
    result={"Version":manifest["Version"],"Files":len(entries)+1,"Bytes":output.stat().st_size,"Sha256":digest(output),"ManifestSha256":digest(payload/"scout-package.json")}
    output.with_suffix(output.suffix+".json").write_text(json.dumps(result,indent=2)+"\n",encoding="utf-8")
    print(json.dumps(result))

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__);p.add_argument("build",type=Path);p.add_argument("output",type=Path);a=p.parse_args();prepare(a.build,a.output)
