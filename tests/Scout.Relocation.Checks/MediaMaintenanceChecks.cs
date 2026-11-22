using Scout.Core;

// Requires the Windows native identity DLL. Built in cloud, executed only during
// native acceptance alongside the existing real physical relocation fixtures.
static class MediaMaintenanceChecks
{
    public static async Task Run(string parent,Action<bool,string> check)
    {
        foreach(bool changed in new[]{false,true})
        {
            string folder=Path.Combine(parent,changed?"media-repair-changed":"media-repair-large"),root=Path.Combine(folder,"files");Directory.CreateDirectory(root);
            string before=Path.Combine(root,"before.png"),after=Path.Combine(root,"after.png");
            const long length=33L*1024*1024;using(var file=File.Create(before))file.SetLength(length);
            var index=new IndexStore(Path.Combine(folder,"catalog.sqlite"));index.ConfigureAccess([root]);await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
            var doc=index.MediaDocuments().Single();var side=new MultimodalStore(Path.Combine(folder,"media.sqlite"));PreparedSourceProof? proof=null;
            for(int i=0;i<4&&proof is null;i++)proof=side.PrepareSourceProof(doc,default);
            check(proof is not null,"native full-source fixture proof completes through resumable hash quanta");
            var vector=new float[256];vector[0]=1;
            side.Publish(new(doc.Path,doc.Title,doc.Root,doc.Stamp,doc.Bytes,"fixture","complete","native fixture",doc.RevisionEpoch),[new("unit","image",null,null,null,vector)],()=>index.IsMediaCurrent(doc),proof);
            DateTime stamp=File.GetLastWriteTimeUtc(before);File.Move(before,after);
            if(changed){using(var file=File.OpenWrite(after))file.WriteByte(1);File.SetLastWriteTimeUtc(after,stamp);}
            await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}var now=index.MediaDocuments().Single();
            var repair=new MediaRelocationMaintenance(index,Path.Combine(folder,"media.sqlite"));
            long previous=0;
            for(int i=0;i<3;i++)
            {
                await repair.ContinueAsync();var snapshot=repair.Snapshot;
                check(snapshot.HashBytes-previous<=16*1024*1024,"background native repair reads at most one 16 MiB source quantum per call");previous=snapshot.HashBytes;
            }
            var hits=side.Search(vector,"fixture",null,d=>index.IsMediaCurrent(new(d.Path,d.Title,d.Root,d.Stamp,d.Bytes,RevisionEpoch:d.RevisionEpoch)),default);
            if(changed)check(hits.Count==0&&side.State().Documents==1,"same-size same-stamp native rewrite never adopts old multimedia vectors or deletes historical ownership");
            else check(hits.Count==1&&hits[0].Hit.Path==now.Path&&repair.Snapshot.Relocated==1&&index.MediaRelocationVersion==1,"independent background repair restores renamed media retrieval without inference or an interactive repair call");
        }
    }
}
