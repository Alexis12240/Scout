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

        var nativeAssets = new[]
        {
            new PackageFile("runtime/llama-b11671-bin-win-vulkan-x64.zip", 1024, "53758a131e48b51b284a41cec997a89446286b90340dd30f33f7e2532d1b7195"),
            new PackageFile("runtime/archives/poppler-26.09.0-0.zip", 1024, "7a6f256a0ddf7536182246a5733331bf4677cbcc34f4663774947ad34556c8d0"),
            new PackageFile("runtime/ffmpeg/ffmpeg.exe", 1024, "57c56e369d5b4873b4d93fc1a1d833cb7cd8bc9325c14b05c34ce60b22842d8a"),
            new PackageFile("runtime/ffmpeg/ffprobe.exe", 1024, "afe05347caaabe479b3c4eae71992b6ec1e11c57266a1d665deb0f9fe9847208"),
            new PackageFile("runtime/archives/whisper-b5454-vulkan-x64.zip", 1024, "e9cafd1c89c998301fe0ce1d3a335c043cf3585de9215db4732fc141a09198ee")
        };

        check(
            Manifest(nativeAssets).ValidatedCopy().Files.Count == 7,
            "official pinned native executables and archives from runtime-lock.json are accepted when hashes match");
        check(
            Manifest(nativeAssets.Select(asset => asset with { Sha256 = asset.Sha256.ToUpperInvariant() }).ToArray()).ValidatedCopy().Files.Count == 7,
            "pinned native asset validation preserves hash case insensitivity");

        foreach (var native in nativeAssets)
        {
            Reject(native with { Sha256 = new string('f', 64) }, "tampered native runtime hash rejected for " + native.Path);
        }

        // Also validate flat runtime/<file> placement and verify on-disk byte tampering fails.
        Reject(new PackageFile("runtime/ffmpeg.exe", 1024, new string('e', 64)), "tampered runtime/ffmpeg.exe hash rejected");
        string nativeCorruptPayload = Path.Combine(root, "native-corrupt-payload");
        string nativeCorruptDest = Path.Combine(root, "native-corrupt-active");
        Directory.CreateDirectory(Path.Combine(nativeCorruptPayload, "runtime", "ffmpeg"));
        File.WriteAllText(Path.Combine(nativeCorruptPayload, "Scout.exe"), "x");
        File.WriteAllText(Path.Combine(nativeCorruptPayload, "Scout.dll"), "x");
        File.WriteAllText(Path.Combine(nativeCorruptPayload, "runtime", "ffmpeg", "ffmpeg.exe"), "not real ffmpeg");
        bool nativeCorruptRejected = false;
        try
        {
            await new TransactionalInstaller(new FixtureHost()).InstallAsync(new(nativeCorruptPayload, nativeCorruptDest, Manifest(nativeAssets[2])));
        }
        catch (InvalidDataException)
        {
            nativeCorruptRejected = true;
        }
        check(nativeCorruptRejected && !Directory.Exists(nativeCorruptDest), "pinned native runtime metadata never bypasses source-byte integrity before publication");
    }
}
