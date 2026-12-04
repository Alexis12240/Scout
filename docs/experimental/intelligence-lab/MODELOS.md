# Modelos candidatos

La línea base es EmbeddingGemma 2 Q8_0, el modelo que ya trae Scout. Antes de probar cualquier modelo hay que fijar su revisión y hash, revisar el soporte en español y confirmar la licencia de los pesos; los no comerciales (NC) quedan fuera de producción.

Las cifras publicadas por los autores usan otros equipos y configuraciones. No se comparan con Scout hasta medirlas en [E02](EXPERIMENTOS.md).

## Embeddings de texto

| Modelo | Por qué probarlo |
|---|---|
| [IBM Granite Embedding R2](https://www.ibm.com/granite/docs/models/embedding) 97M / 311M | Multilingüe, ONNX INT8 ligero. |
| [Bekko](https://huggingface.co/blog/hotchpotch/bekko-embedding) A8M / A25M | Muy pocos parámetros activos. |
| [Model2Vec / Potion](https://github.com/MinishLab/model2vec), Bekko Static | Estáticos, sin Transformer; para autocompletado y primera etapa. |
| [Microsoft BitNet Embedding](https://huggingface.co/microsoft/bitnet-embedding-270m) 270M / 0.6B | Pesos ternarios, pensado para CPU. |
| [Microsoft Harrier OSS](https://huggingface.co/microsoft/harrier-oss-v1-270m) 270M / 0.6B | Precisión multilingüe. |
| [Liquid LFM2.5 Embedding](https://huggingface.co/LiquidAI/LFM2.5-Embedding-350M-GGUF) 350M | GGUF, funciona con el llama.cpp actual. |
| [Multilingual E5 Small](https://huggingface.co/intfloat/multilingual-e5-small) | Referencia pequeña. |
| [Snowflake Arctic Embed](https://huggingface.co/Snowflake) XS / S / M | XS es principalmente inglés. |
| [Qwen3 Embedding 0.6B](https://huggingface.co/Qwen/Qwen3-Embedding-0.6B) | Referencia de precisión. |
| [ModernBERT Embed](https://huggingface.co/answerdotai/ModernBERT-base) | Documentos largos. |
| [Jina v5 Text Nano](https://huggingface.co/jinaai/jina-embeddings-v5-text-nano) | Multilingüe y código; revisar restricción NC. |

## Código

| Modelo | Por qué probarlo |
|---|---|
| [Blink-code-16M](https://huggingface.co/minishlab/blink-code-16M) (FP32 / [INT8](https://huggingface.co/minishlab/blink-code-16M-int8)) | Embedding estático de código, 64 MB en FP32. |

## Imágenes, documentos y video

| Modelo | Nota |
|---|---|
| EmbeddingGemma 2 | Ya está en Scout; es la línea base multimodal. |
| [SigLIP 2](https://arxiv.org/abs/2502.14786) | Texto-imagen multilingüe. |
| [Qwen3-VL Embedding 2B](https://huggingface.co/Qwen/Qwen3-VL-Embedding-2B) | Perfil avanzado; revisar licencia. |
| [OpenEmbed](https://github.com/UCSC-VLAA/OpenEmbed) 0.8B / 2B | **Solo referencia de investigación:** pesos CC BY-NC 4.0. Se compara contra APIs de Google, Amazon y Voyage (Gemini Embedding 2), no contra EmbeddingGemma 2, así que su ventaja sobre el modelo de Scout no está demostrada. |

## Reordenamiento

[ColBERT / PyLate](https://github.com/lightonai/PyLate), aplicado solo a candidatos ambiguos.

## Dictado

| Modelo | Nota |
|---|---|
| [Moonshine](https://github.com/moonshine-ai/moonshine) (streaming) | Primera prueba: pequeño, español e inglés. |
| [Whisper.cpp](https://github.com/ggml-org/whisper.cpp) | Ya está en Scout para transcripción por lotes; probarlo en ventanas cortas. |
| NVIDIA Nemotron streaming ([sherpa-onnx](https://k2-fsa.github.io/sherpa/onnx/)) | Streaming INT8. |
| [Parakeet TDT v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) | Multilingüe, mejor para lotes. |

Si más de un modelo gana, se ofrecen como perfiles opcionales: descarga bajo pedido, verificación por hash y búsqueda léxica como respaldo.
