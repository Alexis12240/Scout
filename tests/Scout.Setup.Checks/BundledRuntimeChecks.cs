using Scout.Setup.Core;

static class BundledRuntimeChecks
{
    internal static async Task Run(string root,Action<bool,string> check)
    {
        const string fixtureHash="2D711642B726B04401627CA9FBAC32F5C8530FB1903CC4DB02258717921A4881";
        var application=new[]{new PackageFile("Scout.exe",1,fixtureHash),new PackageFile("Scout.dll",1,fixtureHash)};
        var weights=new[]{
            new PackageFile("runtime/embeddinggemma-2-Q8_0.gguf",309855456,"2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135"),
            new PackageFile("runtime/mmproj-embeddinggemma-2-Q8_0.gguf",554821024,"c4a8a52691ecef40618438928bdf9e68379b854e24166f292592353db0aab64f"),
            new PackageFile("runtime/speech-models/ggml-base.bin",147951465,"60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe")};
        PackageManifest Manifest(params PackageFile[] files)=>new(1,"Scout","runtime-check",application.Concat(files).ToArray());
        void Reject(PackageFile file,string label)
        {
            bool rejected=false;try{Manifest(file).ValidatedCopy();}catch(InvalidDataException){rejected=true;}
            check(rejected,label);
        }
        check(Manifest(weights).ValidatedCopy().Files.Count==5,"official pinned runtime weight metadata can accompany the application in one immutable transaction");
        check(Manifest(weights.Select(w=>w with{Sha256=w.Sha256.ToUpperInvariant()}).ToArray()).ValidatedCopy().Files.Count==5,"hash casing preserves the same pinned runtime identity");
        foreach(var weight in weights)
        {
            Reject(weight with{Length=weight.Length-1},"wrong byte length rejected for "+weight.Path);
            Reject(weight with{Sha256=new string('0',64)},"foreign hash rejected for "+weight.Path);
        }
        foreach(string path in new[]{"model.gguf","runtime/model.gguf","runtime/other.gguf","runtime/embeddinggemma-2-Q8_0.GGUF","RUNTIME/embeddinggemma-2-Q8_0.gguf","runtime/embeddinggemma-2-Q8_0.gguf.","runtime/embeddinggemma-2-Q8_0.gguf:stream","runtime/sub/../embeddinggemma-2-Q8_0.gguf","models/embeddinggemma-2-Q8_0.gguf","runtime/models/embeddinggemma-2-Q8_0.gguf","runtime/speech-models/ggml-small.bin","ggml-base.bin","runtime/speech-models/GGML-BASE.BIN","runtime/settings.json","runtime/data/index.sqlite"})
            Reject(weights[0] with{Path=path},"runtime exception does not admit user data or Windows aliases: "+path);
        bool duplicate=false;
        try{Manifest(weights[0],weights[0] with{Path="runtime\\embeddinggemma-2-Q8_0.gguf"}).ValidatedCopy();}catch(InvalidDataException){duplicate=true;}
        check(duplicate,"slash aliases of a bundled weight cannot collide in the manifest");

        // Official manifest metadata cannot bless an arbitrary local model: the
        // regular source-byte verification still runs before a destination exists.
        string payload=Path.Combine(root,"runtime-corrupt-payload"),destination=Path.Combine(root,"runtime-corrupt-active");
        Directory.CreateDirectory(Path.Combine(payload,"runtime"));
        File.WriteAllText(Path.Combine(payload,"Scout.exe"),"x");File.WriteAllText(Path.Combine(payload,"Scout.dll"),"x");
        File.WriteAllText(Path.Combine(payload,"runtime","embeddinggemma-2-Q8_0.gguf"),"not the pinned model");
        bool corrupt=false;
        try{await new TransactionalInstaller(new FixtureHost()).InstallAsync(new(payload,destination,Manifest(weights[0])));}
        catch(InvalidDataException){corrupt=true;}
        check(corrupt&&!Directory.Exists(destination),"official weight metadata never bypasses source-byte integrity before publication");
    }
}
