"""Record this delivery against its pre-edit backup, without touching application stores."""
import hashlib,json,pathlib,sqlite3,zipfile,datetime

root=pathlib.Path(__file__).resolve().parents[1]
backup=root.parent/'backups/CORE01-pre-desarrollo-2026-10-20.zip'
def sha(data):return hashlib.sha256(data).hexdigest()
with zipfile.ZipFile(backup) as archive:
    original={n:sha(archive.read(n)) for n in archive.namelist() if not n.endswith('/')}
current={}
for folder in ('src','native','tools','tests'):
    for p in (root/folder).rglob('*'):
        if p.is_file() and not set(p.relative_to(root).parts)&{'bin','obj','target','__pycache__'}:
            current[p.relative_to(root).as_posix()]=sha(p.read_bytes())
changes=[dict(Path=n,Before=original.get(n),After=current.get(n),Status='added' if n not in original else 'removed' if n not in current else 'changed') for n in sorted(original.keys()|current.keys()) if original.get(n)!=current.get(n)]
data=root/'.evaluation/core01-data'
def query(file,sql):
    with sqlite3.connect((data/file).as_uri()+'?mode=ro',uri=True) as db:
        db.execute('pragma query_only=on')
        return db.execute(sql).fetchall()
snapshot=dict(
    files=query('index.sqlite','select count(*) from files'),
    jobs=query('semantic-jobs.sqlite','select state,count(*) from semantic_job group by state'),
    graph=query('index.sqlite.work-graph.sqlite','select stage,state,count(*) from work_node group by stage,state'),
    timelines=query('semantic-multimodal.sqlite','select path,duration,completed from media_timeline'),
    transcriptWindows=query('transcripts.sqlite','select path,start,end,length(text) from transcript_window'),
    cursor=query('changes.sqlite','select * from ntfs_cursor'))
report=dict(CapturedAt=datetime.datetime.now(datetime.timezone.utc).isoformat(),Backup=str(backup),BackupSha256=sha(backup.read_bytes()),Changes=changes,Binaries={p.name:sha(p.read_bytes()) for p in (root/'candidates/core01').glob('*') if p.name in ('Scout.dll','Scout.Core.dll','scout_identity.dll','Scout.exe')},IsolatedSnapshot=snapshot)
output=root/'docs/CORE01_EVIDENCIA_2026-10-20.json'
output.write_text(json.dumps(report,indent=2,ensure_ascii=False),encoding='utf-8')
print(output)
print(f'{len(changes)} source files changed from pre-edit backup; isolated data only.')
