using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Scout;

/// <summary>x64 ABI pinned to llama.cpp b11671. Lives only in the isolated worker.
/// Struct sizes and offsets follow the bundled include/llama.h and tools/mtmd/mtmd.h.</summary>
internal sealed class NativeLlamaApi : IDisposable
{
    IntPtr model, context, projector;
    readonly LlamaBackendOptions options;
    // ggml installs a process-wide terminate handler in its DLL initializer.
    // Keep its module loaded while scoring/unloading CPU plugin candidates.
    static IntPtr baseModule;
    static readonly object initLock = new();
    static string? resolvedDirectory;
    static bool resolverRegistered;
    static bool backendInitialized;
    internal NativeLlamaApi(LlamaBackendOptions options)
    {
        this.options = options;
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("llama.cpp requiere x64.");
        Initialize(Path.GetDirectoryName(options.Server.Path)!, options.Device == "none");
        try
        {
            var parameters = llama_model_default_params(); parameters.GpuLayers = options.Device == "none" ? 0 : 99;
            IntPtr devices = IntPtr.Zero;
            try
            {
                devices = Marshal.AllocHGlobal(IntPtr.Size * 2); Marshal.WriteIntPtr(devices, IntPtr.Zero); Marshal.WriteIntPtr(devices, IntPtr.Size, IntPtr.Zero); parameters.Devices = devices;
                if (options.Device != "none")
                {
                    var device = ggml_backend_dev_by_name(options.Device);
                    if (device == IntPtr.Zero) throw new InvalidOperationException("Dispositivo nativo no disponible.");
                    Marshal.WriteIntPtr(devices, device); Marshal.WriteIntPtr(devices, IntPtr.Size, IntPtr.Zero); parameters.Devices = devices;
                }
                model = llama_model_load_from_file(options.Model.Path, parameters);
            }
            finally { if (devices != IntPtr.Zero) Marshal.FreeHGlobal(devices); }
            if (model == IntPtr.Zero) throw new InvalidOperationException("No se pudo cargar el modelo nativo.");
            if (llama_model_n_embd_out(model) != options.NativeDimension) throw new InvalidDataException("Dimensión nativa inesperada.");
            var cp = llama_context_default_params(); cp.Context = (uint)options.ContextTokens; cp.Batch = cp.Microbatch = (uint)options.BatchTokens;
            cp.Sequences = (uint)Math.Max(1, options.MaxSequences); cp.Threads = cp.BatchThreads = options.Threads; cp.Embeddings = 1; cp.Pooling = 1; cp.Attention = 1; cp.OffloadKqv = cp.OpOffload = (byte)(options.Device == "none" ? 0 : 1);
            context = llama_init_from_model(model, cp);
            if (context == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear el contexto nativo.");
            if (options.Projector is not null)
            {
                var mp = mtmd_context_params_default(); mp.Gpu = (byte)(options.ProjectorDevice == "none" ? 0 : 1); mp.Threads = options.Threads; mp.Warmup = 0; mp.MinTokens = 70; mp.MaxTokens = 280;
                mp.Device = options.ProjectorDevice == "none" ? IntPtr.Zero : ggml_backend_dev_by_name(options.ProjectorDevice);
                projector = mtmd_init_from_file(options.Projector.Path, model, mp);
                if (projector == IntPtr.Zero) throw new InvalidOperationException("No se pudo cargar el proyector nativo.");
            }
        }
        catch { Dispose(); throw; }
    }
    static IntPtr ResolveNativeLibrary(string name, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name is not ("llama.dll" or "mtmd.dll" or "ggml-base.dll" or "ggml.dll"))
        {
            return IntPtr.Zero;
        }
        string? directory = System.Threading.Volatile.Read(ref resolvedDirectory);
        if (string.IsNullOrEmpty(directory))
        {
            return IntPtr.Zero;
        }
        return NativeLibrary.Load(Path.Combine(directory, name));
    }

    static void Initialize(string directory, bool cpuOnly = false)
    {
        lock (initLock)
        {
            SetDefaultDllDirectories(0x1000 | 0x400);
            AddDllDirectory(directory);
            System.Threading.Volatile.Write(ref resolvedDirectory, directory);
            if (!resolverRegistered)
            {
                resolverRegistered = true;
                NativeLibrary.SetDllImportResolver(typeof(NativeLlamaApi).Assembly, ResolveNativeLibrary);
            }
            if (baseModule == IntPtr.Zero)
            {
                baseModule = NativeLibrary.Load(Path.Combine(directory, "ggml-base.dll"));
            }
            if (cpuOnly)
            {
                string? best = null;
                int bestScore = 0;
                foreach (string path in Directory.EnumerateFiles(directory, "ggml-cpu-*.dll").Order(StringComparer.Ordinal))
                {
                    IntPtr library = NativeLibrary.Load(path);
                    try
                    {
                        if (!NativeLibrary.TryGetExport(library, "ggml_backend_score", out var pointer))
                        {
                            continue;
                        }
                        int score = Marshal.GetDelegateForFunctionPointer<BackendScore>(pointer)();
                        if (score > bestScore)
                        {
                            best = path;
                            bestScore = score;
                        }
                    }
                    finally
                    {
                        NativeLibrary.Free(library);
                    }
                }
                if (best is null || ggml_backend_load(best) == IntPtr.Zero)
                {
                    throw new InvalidOperationException("No hay backend CPU compatible.");
                }
            }
            else
            {
                ggml_backend_load_all_from_path(directory);
            }
            if (!backendInitialized)
            {
                llama_backend_init();
                backendInitialized = true;
            }
        }
    }
    internal static LlamaDevice[] Devices(string directory)
    {
        Initialize(directory); var devices = new System.Collections.Generic.List<LlamaDevice>();
        for (nuint i = 0; i < ggml_backend_dev_count(); i++)
        {
            var device = ggml_backend_dev_get(i); int type = ggml_backend_dev_type(device);
            if (type is not (1 or 2)) continue;
            string id = Marshal.PtrToStringUTF8(ggml_backend_dev_name(device))!;
            string name = Marshal.PtrToStringUTF8(ggml_backend_dev_description(device))!;
            devices.Add(new(id, name, id + ": " + name, type == 2));
        }
        return devices.ToArray();
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int BackendScore();
    [DllImport("ggml.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr ggml_backend_load([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("ggml.dll", CallingConvention = CallingConvention.Cdecl)] static extern nuint ggml_backend_dev_count();
    [DllImport("ggml.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr ggml_backend_dev_get(nuint index);
    [DllImport("ggml-base.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ggml_backend_dev_type(IntPtr device);
    [DllImport("ggml-base.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr ggml_backend_dev_name(IntPtr device);
    [DllImport("ggml-base.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr ggml_backend_dev_description(IntPtr device);
    internal float[] Embed(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text); var tokens = new int[Math.Min(options.ContextTokens, options.BatchTokens)];
        int count = llama_tokenize(llama_model_get_vocab(model), utf8, utf8.Length, tokens, tokens.Length, 1, 0);
        if (count <= 0 || count > tokens.Length - 8) throw new InvalidDataException("Entrada fuera del presupuesto de tokens; no se trunca.");
        var pin = GCHandle.Alloc(tokens, GCHandleType.Pinned);
        try
        {
            Clear(); var batch = llama_batch_get_one(pin.AddrOfPinnedObject(), count);
            int result = llama_model_has_encoder(model) != 0 ? llama_encode(context, batch) : llama_decode(context, batch);
            if (result != 0) throw new InvalidOperationException("Falló la inferencia nativa: " + result);
            return Vector();
        }
        finally { pin.Free(); }
    }
    internal float[][] EmbedBatch(IReadOnlyList<string> texts) => EmbedBatch(texts, out _);
    internal float[][] EmbedBatch(IReadOnlyList<string> texts, out int maxSubBatchSize)
    {
        if (texts is null || texts.Count == 0)
        {
            throw new ArgumentException("El lote de textos está vacío.", nameof(texts));
        }
        if (texts.Count == 1)
        {
            maxSubBatchSize = 1;
            return [Embed(texts[0])];
        }
        int maxBatchTokens = Math.Min(options.ContextTokens, options.BatchTokens);
        int tokenBudget = maxBatchTokens - 8;
        if (tokenBudget < 1)
        {
            throw new InvalidOperationException("Presupuesto de tokens inválido.");
        }
        IntPtr vocab = llama_model_get_vocab(model);
        var buffer = new int[maxBatchTokens];
        var tokenized = new (int Index, int[] Tokens)[texts.Count];
        for (int i = 0; i < texts.Count; i++)
        {
            string text = texts[i] ?? throw new ArgumentException("Texto nulo en el lote.", nameof(texts));
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            int count = llama_tokenize(vocab, utf8, utf8.Length, buffer, buffer.Length, 1, 0);
            if (count <= 0 || count > tokenBudget)
            {
                throw new InvalidDataException("Entrada fuera del presupuesto de tokens; no se trunca.");
            }
            var tokens = new int[count];
            Array.Copy(buffer, tokens, count);
            tokenized[i] = (i, tokens);
        }
        // Length-bucketed packing: group sequences of similar token count into the same
        // GPU sub-batch to minimize attention padding and pack more short chunks per call.
        Array.Sort(tokenized, static (a, b) => a.Tokens.Length.CompareTo(b.Tokens.Length));
        int maxSequences = Math.Max(1, options.MaxSequences);
        var output = new float[texts.Count][];
        var sortedTokens = new int[tokenized.Length][];
        var sortedOutput = new float[tokenized.Length][];
        for (int i = 0; i < tokenized.Length; i++)
        {
            sortedTokens[i] = tokenized[i].Tokens;
        }
        maxSubBatchSize = 0;
        int offset = 0;
        while (offset < sortedTokens.Length)
        {
            int subCount = 0;
            int subTokens = 0;
            while (offset + subCount < sortedTokens.Length && subCount < maxSequences)
            {
                int nextTokens = sortedTokens[offset + subCount].Length;
                if (subCount > 0 && subTokens + nextTokens > tokenBudget)
                {
                    break;
                }
                subTokens += nextTokens;
                subCount++;
            }
            maxSubBatchSize = Math.Max(maxSubBatchSize, subCount);
            ProcessSubBatch(sortedTokens, offset, subCount, sortedOutput);
            offset += subCount;
        }
        for (int i = 0; i < tokenized.Length; i++)
        {
            output[tokenized[i].Index] = sortedOutput[i];
        }
        return output;
    }
    void ProcessSubBatch(int[][] tokenized, int offset, int count, float[][] output)
    {
        Clear();
        var batch = llama_batch_ext_init(context);
        if (batch == IntPtr.Zero)
        {
            throw new InvalidOperationException("No se pudo crear el lote nativo.");
        }
        try
        {
            int[] position = new int[4];
            for (int sequence = 0; sequence < count; sequence++)
            {
                int[] tokens = tokenized[offset + sequence];
                for (int tokenIndex = 0; tokenIndex < tokens.Length; tokenIndex++)
                {
                    int index = llama_batch_ext_add_token(batch, sequence, tokens[tokenIndex]);
                    position[0] = tokenIndex;
                    if (index < 0 || llama_batch_ext_set_pos(batch, index, position) == 0 || llama_batch_ext_set_output_embd(batch, index, 1) == 0)
                    {
                        throw new InvalidDataException("No se pudo preparar la secuencia del lote.");
                    }
                }
            }
            int result = llama_process(context, 0, batch);
            if (result != 0)
            {
                throw new InvalidOperationException("Falló la inferencia nativa por lote: " + result);
            }
            for (int sequence = 0; sequence < count; sequence++)
            {
                output[offset + sequence] = Vector(sequence);
            }
        }
        finally
        {
            llama_batch_ext_free(batch);
        }
    }
    internal float[] EmbedMedia(byte[] bytes)
    {
        if (projector == IntPtr.Zero) throw new InvalidOperationException("Proyector no cargado.");
        BitmapWrapper bitmap = default;
        IntPtr chunks = IntPtr.Zero;
        IntPtr text = IntPtr.Zero;
        try
        {
            bitmap = mtmd_helper_bitmap_init_from_buf(projector, bytes, (nuint)bytes.Length, 0, mtmd_helper_init_opt_default());
            if (bitmap.Bitmap == IntPtr.Zero || bitmap.Video != IntPtr.Zero)
            {
                throw new InvalidDataException("Derivado multimedia no admitido.");
            }
            string marker = Marshal.PtrToStringUTF8(mtmd_get_marker(projector))
                ?? throw new InvalidDataException("Marcador multimodal no disponible.");
            chunks = mtmd_input_chunks_init();
            if (chunks == IntPtr.Zero)
            {
                throw new InvalidOperationException("No se pudieron inicializar los fragmentos multimedia.");
            }
            text = Marshal.StringToCoTaskMemUTF8(marker);
            var input = new InputText { Text = text, Length = (nuint)Encoding.UTF8.GetByteCount(marker), Special = 1 };
            if (mtmd_tokenize(projector, chunks, ref input, [bitmap.Bitmap], 1) != 0) throw new InvalidDataException("No se pudo preparar el medio.");
            if (mtmd_helper_get_n_tokens(chunks) > (nuint)Math.Min(options.ContextTokens, options.BatchTokens)) throw new InvalidDataException("Medio fuera del contexto.");
            Clear(); var mixed = llama_batch_ext_init(context); if (mixed == IntPtr.Zero) throw new InvalidOperationException("No se pudo crear el lote mixto.");
            try
            {
                int position = 0;
                void Place(int index)
                {
                    if (index < 0 || llama_batch_ext_set_pos(mixed, index, [position, 0, 0, 0]) == 0 || llama_batch_ext_set_output_embd(mixed, index, 1) == 0) throw new InvalidDataException("No se pudo preparar la posición multimodal.");
                    position++;
                }
                int width = llama_model_n_embd_inp(model);
                for (nuint i = 0; i < mtmd_input_chunks_size(chunks); i++)
                {
                    var chunk = mtmd_input_chunks_get(chunks, i);
                    if (mtmd_input_chunk_get_type(chunk) == 0)
                    {
                        var tokens = mtmd_input_chunk_get_tokens_text(chunk, out var count);
                        for (int j = 0; j < checked((int)count); j++) Place(llama_batch_ext_add_token(mixed, 0, Marshal.ReadInt32(tokens, j * 4)));
                    }
                    else
                    {
                        if (mtmd_encode_chunk(projector, chunk) != 0) throw new InvalidOperationException("Falló el encoder multimedia.");
                        var rows = mtmd_get_output_embd(projector); if (rows == IntPtr.Zero) throw new InvalidDataException("Encoder sin filas.");
                        int count = checked((int)mtmd_input_chunk_get_n_tokens(chunk));
                        for (int row = 0; row < count; row++) Place(llama_batch_ext_add_embd(mixed, 0, new NativeEmbedding { Data = IntPtr.Add(rows, checked(row * width * 4)), Rows = 1, Width = (nuint)width }));
                    }
                }
                if (llama_process(context, 0, mixed) != 0) throw new InvalidOperationException("Falló la inferencia multimedia conjunta.");
                return Vector();
            }
            finally { llama_batch_ext_free(mixed); }
        }
        finally
        {
            if (text != IntPtr.Zero) Marshal.FreeCoTaskMem(text);
            if (chunks != IntPtr.Zero) mtmd_input_chunks_free(chunks);
            if (bitmap.Bitmap != IntPtr.Zero) mtmd_bitmap_free(bitmap.Bitmap);
        }
    }
    void Clear() { var memory = llama_get_memory(context); if (memory != IntPtr.Zero) llama_memory_clear(memory, 1); }
    float[] Vector(int sequence = 0)
    {
        var pointer = llama_get_embeddings_seq(context, sequence); if (pointer == IntPtr.Zero) throw new InvalidDataException("Pooling sin vector.");
        var vector = new float[Scout.Core.SemanticModelContract.Dimension]; Marshal.Copy(pointer, vector, 0, vector.Length);
        double norm = vector.Sum(v => (double)v * v); if (norm <= 0 || !double.IsFinite(norm) || vector.Any(v => !float.IsFinite(v))) throw new InvalidDataException("Vector inválido.");
        double length = Math.Sqrt(norm); for (int i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / length); return vector;
    }
    public void Dispose() { if (projector != IntPtr.Zero) { mtmd_free(projector); projector = IntPtr.Zero; } if (context != IntPtr.Zero) { llama_free(context); context = IntPtr.Zero; } if (model != IntPtr.Zero) { llama_model_free(model); model = IntPtr.Zero; } }
    [StructLayout(LayoutKind.Sequential)] internal struct NativeEmbedding { public IntPtr Data; public nuint Rows, Width; }
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_model_n_embd_inp(IntPtr model);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr llama_batch_ext_init(IntPtr context);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern void llama_batch_ext_free(IntPtr batch);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_batch_ext_add_token(IntPtr batch, int sequence, int token);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_batch_ext_add_embd(IntPtr batch, int sequence, NativeEmbedding embedding);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern byte llama_batch_ext_set_pos(IntPtr batch, int index, int[] position);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern byte llama_batch_ext_set_output_embd(IntPtr batch, int index, byte value);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_process(IntPtr context, int type, IntPtr batch);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern nuint mtmd_input_chunks_size(IntPtr chunks);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mtmd_input_chunks_get(IntPtr chunks, nuint index);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern int mtmd_input_chunk_get_type(IntPtr chunk);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mtmd_input_chunk_get_tokens_text(IntPtr chunk, out nuint count);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern nuint mtmd_input_chunk_get_n_tokens(IntPtr chunk);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern int mtmd_encode_chunk(IntPtr context, IntPtr chunk);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mtmd_get_output_embd(IntPtr context);
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    internal struct ModelParams
    { [FieldOffset(0)] public IntPtr Devices; [FieldOffset(16)] public int GpuLayers; }
    [StructLayout(LayoutKind.Explicit, Size = 168)]
    internal struct ContextParams
    {
        [FieldOffset(0)] public uint Context; [FieldOffset(4)] public uint Batch; [FieldOffset(8)] public uint Microbatch; [FieldOffset(12)] public uint Sequences;
        [FieldOffset(28)] public int Threads; [FieldOffset(32)] public int BatchThreads; [FieldOffset(44)] public int Pooling; [FieldOffset(48)] public int Attention; [FieldOffset(136)] public byte Embeddings; [FieldOffset(137)] public byte OffloadKqv; [FieldOffset(139)] public byte OpOffload;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Batch { public int Count; public IntPtr Tokens, Embeddings, Positions, SequenceCounts, Sequences, Logits; }
    [StructLayout(LayoutKind.Explicit, Size = 96)]
    internal struct ProjectorParams
    { [FieldOffset(0)] public byte Gpu; [FieldOffset(8)] public IntPtr Device; [FieldOffset(20)] public int Threads; [FieldOffset(44)] public byte Warmup; [FieldOffset(48)] public int MinTokens; [FieldOffset(52)] public int MaxTokens; }
    [StructLayout(LayoutKind.Sequential)] internal struct InputText { public IntPtr Text; public nuint Length; public byte Special, ParseSpecial; }
    [StructLayout(LayoutKind.Sequential)] internal struct BitmapWrapper { public IntPtr Bitmap, Video; }
    [StructLayout(LayoutKind.Sequential)] internal struct HelperOptions { public float Fps; public IntPtr Directory; public long Interval; }
    [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr AddDllDirectory(string path);
    [DllImport("ggml.dll", CallingConvention = CallingConvention.Cdecl)] static extern void ggml_backend_load_all_from_path([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("ggml.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr ggml_backend_dev_by_name([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern void llama_backend_init();
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern ModelParams llama_model_default_params();
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern ContextParams llama_context_default_params();
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr llama_model_load_from_file([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ModelParams parameters);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr llama_init_from_model(IntPtr model, ContextParams parameters);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_model_n_embd_out(IntPtr model);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern byte llama_model_has_encoder(IntPtr model);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr llama_model_get_vocab(IntPtr model);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_tokenize(IntPtr vocab, byte[] text, int length, [Out] int[] tokens, int capacity, byte special, byte parse);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern Batch llama_batch_get_one(IntPtr tokens, int count);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_encode(IntPtr context, Batch batch);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern int llama_decode(IntPtr context, Batch batch);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr llama_get_memory(IntPtr context);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern void llama_memory_clear(IntPtr memory, byte data);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr llama_get_embeddings_seq(IntPtr context, int sequence);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern void llama_free(IntPtr context);
    [DllImport("llama.dll", CallingConvention = CallingConvention.Cdecl)] static extern void llama_model_free(IntPtr model);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern ProjectorParams mtmd_context_params_default();
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mtmd_init_from_file([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr model, ProjectorParams parameters);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mtmd_free(IntPtr context);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern HelperOptions mtmd_helper_init_opt_default();
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern BitmapWrapper mtmd_helper_bitmap_init_from_buf(IntPtr context, byte[] bytes, nuint length, byte placeholder, HelperOptions options);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mtmd_input_chunks_init();
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mtmd_get_marker(IntPtr context);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern int mtmd_tokenize(IntPtr context, IntPtr chunks, ref InputText text, IntPtr[] bitmaps, nuint count);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern nuint mtmd_helper_get_n_tokens(IntPtr chunks);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern int mtmd_helper_eval_chunks(IntPtr projector, IntPtr context, IntPtr chunks, int past, int sequence, int batch, byte last, out int next);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mtmd_input_chunks_free(IntPtr chunks);
    [DllImport("mtmd.dll", CallingConvention = CallingConvention.Cdecl)] static extern void mtmd_bitmap_free(IntPtr bitmap);
}
