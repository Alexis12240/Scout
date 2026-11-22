using System.IO.Compression;
using System.Text.Json;
using Scout;
using Scout.Core;

var output=Path.Combine(Environment.CurrentDirectory,".evaluation","requirements-"+Guid.NewGuid().ToString("N"));
var root=Path.Combine(output,"library");Directory.CreateDirectory(root);
ScoutSettings.ConfigureDataDirectory(Path.Combine(output,"profile"));
int checks=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);checks++;}
var path=Path.Combine(root,"original.txt");File.WriteAllText(path,"galaxia contenido estable");
var index=new IndexStore(Path.Combine(ScoutSettings.DataDirectory,"index.sqlite"));await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
var before=index.Documents().Single();var identity=index.CatalogEntries().Single();
var semantic=new SemanticStore(Path.Combine(ScoutSettings.DataDirectory,"semantic.sqlite"));
var vector=new float[256];vector[0]=1;
const string profile="synthetic-contract-only";
semantic.Put(before,profile,[index.DocumentBody(path)],[vector],256);
var cache=new SemanticEmbeddingCache(Path.Combine(ScoutSettings.DataDirectory,"semantic.sqlite"));
string priorInput=EmbeddingText.Document(before.Title,index.DocumentBody(path));cache.Put(profile,256,[priorInput],[vector],default);
var moved=Path.Combine(root,"renamed.txt");File.Move(path,moved);
await index.UpdatePathsAsync([path,moved],[root]);await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
var after=index.Documents().Single();
Check(index.CatalogEntries().Single(e=>e.Path==moved).FileId==identity.FileId,"physical identity retained after real rename");
Check(index.SearchContent("galaxia").Single().Path==moved,"lexical content follows real rename");
var relocation=semantic.RelocateExactMoves(index,profile,256);
bool reuse=semantic.Current(after,profile);
string nextInput=EmbeddingText.Document(semantic.InputTitle(after,profile),index.DocumentBody(moved));
int cacheHits=cache.Find(profile,256,[nextInput],default).Count;
Check(reuse&&priorInput==nextInput&&cacheHits==1&&relocation.ReusedChunks==1,"physical rename retains semantic membership and exact original model input without inference");

void Office(string file,string entry,string xml)
{using var zip=ZipFile.Open(Path.Combine(root,file),ZipArchiveMode.Create);using var writer=new StreamWriter(zip.CreateEntry(entry).Open());writer.Write(xml);}
Office("word.docx","word/document.xml","<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>nebulosa documento</w:t></w:r></w:p></w:body></w:document>");
Office("office.odt","content.xml","<office:document-content xmlns:office='urn:oasis:names:tc:opendocument:xmlns:office:1.0' xmlns:text='urn:oasis:names:tc:opendocument:xmlns:text:1.0'><office:body><office:text><text:p>nebulosa documento</text:p></office:text></office:body></office:document-content>");
Check(ContentReader.ReadDetailed(Path.Combine(root,"word.docx")).Text.Contains("nebulosa"),"DOCX XML text extracted from real ZIP fixture");
Check(ContentReader.ReadDetailed(Path.Combine(root,"office.odt")).Text.Contains("nebulosa"),"ODT XML text extracted from real ZIP fixture");
var unsupported=new List<object>();
foreach(string name in new[]{"picture.png","recording.wav","movie.mp4"})
{
    // Arbitrary bytes: this tests conservative unsupported state and name discovery,
    // not format decoding, OCR, ASR or any visual/audio quality.
    var file=Path.Combine(root,name);File.WriteAllBytes(file,[1,2,3,4]);
    var extraction=ContentReader.ReadDetailed(file);
    Check(extraction.Coverage==ExtractionCoverage.Unsupported&&extraction.Text.Length==0,name+" default channel does not fabricate extraction");
    unsupported.Add(new{extension=Path.GetExtension(name),coverage=extraction.Coverage.ToString(),extraction.Reason});
}
await index.IndexMetadataAsync([root],null,default);while(await index.ContinueExtractionAsync(TimeSpan.FromSeconds(30),256)>0){}
Check(new[]{"picture","recording","movie"}.All(n=>index.SearchNames(n).Count==1),"unsupported media remain discoverable by name");
File.WriteAllText(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new{schema=1,audit_complete=true,section_complete=false,checks,
    rename=new{physical_identity_preserved=true,semantic_current_after_rename=reuse,exact_cache_hits_after_rename=cacheHits,zero_reinference_supported=true},
    unsupported_media=unsupported,scope="Synthetic files and vectors; absence checks are not completed features or media quality claims."},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"{checks} checks passed; rename requirement validated; fixture={output}");
