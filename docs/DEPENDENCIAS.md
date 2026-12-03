# Dependencias de Scout

Las licencias redistribuidas se conservan en `docs/licenses/` (y en `payload/licenses` de los paquetes compilados).

---

## 1. Paquetes NuGet (.NET 10)

| Componente | Paquetes y versiones fijadas en `.csproj` | Licencia |
|---|---|---|
| **`Scout.Core`** | `Microsoft.Data.Sqlite` `10.0.13`, `SQLitePCLRaw.bundle_e_sqlite3` `3.0.5`, `PdfPig` `0.1.9` | MIT / Apache-2.0 |
| **`Scout.App`** | `Microsoft.Web.WebView2` `1.0.2903.40`, `NAudio.Wasapi` `2.2.1`, `System.Management` `10.0.13` | Ver `docs/licenses/` y MIT |
| **Fuentes y UI** | Inter 4.1 (TTF estáticos integrados en `Scout.App/Assets/Fonts/` y `Scout.Setup/Fonts/`), geometrías derivadas de Lucide y Tabler | SIL OFL 1.1 / ISC / MIT |

---

## 2. Componente nativo Rust (`native/scout_identity`) y lanzador (`Scout.KeyBridge`)

- `native/scout_identity/Cargo.toml`: `cdylib` (`scout_identity.dll`), edición Rust `2024`, compilado en Release (`lto = true`, `codegen-units = 1`, `panic = "abort"`) para `x86_64-pc-windows-msvc` mediante `Scout.Build native` (o el gancho MSBuild interno `tools/Build-ScoutNative.ps1`).
- `src/Scout.KeyBridge/launcher.rs`: entrada nativa mínima (~9 KiB) compilada con `Scout.Build keybridge` para aislar el entorno del proceso elevado del atajo.

---

## 3. Runtime nativo externo fijado (`semantic/runtime-lock.json`)

La edición normal (`SCOUT_NATIVE_ONLY=true`) no incluye Python ni PyTorch. Los artefactos externos se validan por SHA-256 mediante `tools/Prepare-Core01Runtime.py` (ver [CORE01_RUNTIME_PORTABLE.md](CORE01_RUNTIME_PORTABLE.md)):

| Clave en lock | Artefacto fijado | Versión / Origen | Licencia |
|---|---|---|---|
| `llama` | `llama-b11671-bin-win-vulkan-x64.zip` | `llama.cpp b11671` Vulkan x64 | MIT |
| `model` | `embeddinggemma-2-Q8_0.gguf` (309 855 456 B) | `ggml-org/embeddinggemma-2-GGUF` (`bfcd2987…`) | Gemma terms |
| `projector` | `mmproj-embeddinggemma-2-Q8_0.gguf` (554 821 024 B) | Proyector multimodal pareado Q8_0 | Gemma terms |
| `poppler` | `poppler-26.09.0-0.zip` | `poppler-windows 26.09.0-0` | GPL-2.0-or-later |
| `ffmpeg` / `ffprobe` | `ffmpeg.exe`, `ffprobe.exe` | `Gyan.FFmpeg 9.0.1 full build` | GPL-3.0 |
| `whisper` | `whisper-b5454-vulkan-x64.zip` (`e9cafd1c…`) | `whisper.cpp b5454` Vulkan x64 (reproducible vía `tools/Build-WhisperVulkan.ps1`) | MIT |
| `speech_model` | `ggml-base.bin` (147 951 465 B) | `ggerganov/whisper.cpp` (`0b364b56…`) | MIT |
| `speech_vad` | `ggml-silero-v6.2.0.bin` (885 098 B) | `ggml-org/whisper-vad` Silero v6.2.0 | MIT |
| `pdfium` (opcional en `inputs`) | `pdfium-win-x64.tgz` (4 052 362 B, `7af887b8…`) | `bblanchon/pdfium-binaries` `chromium/8193` | BSD-3-Clause / Apache-2.0 |

Runtimes opcionales aprovisionados automáticamente bajo demanda por `RuntimeProvisioner` (SHA-256 fijado, reanudación HTTP `.partial` hacia `%LOCALAPPDATA%\Scout\runtimes` sin UAC):
- **NVIDIA CUDA (`llama.cpp b11671`, cuando se detecta GPU NVIDIA y `AutoProvisionCuda=true`):** `llama-b11671-bin-win-cuda-12.4-x64.zip` (`266 594 165 B`, `8a8d32e2…`, MIT) + `cudart-llama-bin-win-cuda-12.4-x64.zip` (`391 443 627 B`, `8c79a9b2…`).
- **PDFium (`pdfium.dll` si no se incluyó en el paquete base):** `pdfium-win-x64.tgz` (`4 052 362 B`, `7af887b8…`).

Modelos ASR adicionales descargables bajo petición del usuario en `ModelCatalog` (**Ajustes → Semántica → Modelos**, verificados por SHA-256):
- `whisper-small-q5_1` (`ggml-small-q5_1.bin`, 190 085 487 B, CPU, MIT).
- `whisper-large-v3-turbo-q5_0` (`ggml-large-v3-turbo-q5_0.bin`, 574 041 195 B, GPU, MIT).

---

## 4. Instalador y motor de referencia opcional

- **Instalador actual:** `Scout.Setup` + `Scout.Setup.Core` (WPF `.NET 10` self-contained `win-x64`, reemplaza al antiguo `NSIS` de la línea `0.10`–`0.12`). Ver [../src/Scout.Setup/README.md](../src/Scout.Setup/README.md).
- **Motor Python de referencia (excluido por defecto):** `semantic/embedding_worker.py` + `semantic/model-lock.json` (`google/embeddinggemma-2` FP32). Solo se compila si se pasa `-p:ScoutIncludePythonReference=true`.
