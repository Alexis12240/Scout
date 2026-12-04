# Scout Intelligence Lab

Rama de investigación. Nada de esto está en producción ni se fusiona con `main` hasta que su experimento lo justifique.

## Objetivo

Que Scout encuentre el archivo correcto por lo que contiene o hace, aunque no recuerdes su nombre: rápido, sin conexión, en equipos modestos y sin notarse en segundo plano.

Scout devuelve archivos, la ubicación exacta (página, línea o segundo) y una vista previa. No genera explicaciones, no conversa y nunca ejecuta acciones a partir del contenido de un archivo.

## Reglas

- **Medir antes de adoptar.** Cada cambio necesita línea base, comando reproducible y resultado en el mismo equipo. Las cifras de terceros son orientativas.
- **Primero hacer menos trabajo, después hacerlo más rápido.** Cotas, filtros, caché y cómputo incremental antes que SIMD o código nativo.
- **Ligero y local.** Sin servicios externos, dependencias pesadas ni descargas automáticas. Lo opcional va detrás de una feature flag desactivada.
- **Datos intactos.** No se tocan índices, modelos, dimensiones ni datos del usuario sin autorización (ver [`AGENTS.md`](../../../AGENTS.md)).

## Punto de partida (`main`, 0.13.41)

- **Embeddings:** EmbeddingGemma 2 Q8_0 (GGUF vía llama.cpp, multimodal), 256D por defecto. Seleccionables: EmbeddingGemma 2 BF16, EmbeddingGemma 300M y Nomic Embed v1.5.
- **Búsqueda:** híbrida FTS5 + vectores, fusión RRF con aporte semántico calibrado, puntuación exacta en Rust SIMD (`scout_score_block_f32`).
- **Voz:** Whisper (base, small, large-v3-turbo) para transcribir audio y video.
- **Sistema:** catálogo NTFS/USN sin elevación, scheduler DAG durable, `ResourceGovernor` y prueba de contenido SHA-256 reanudable.

## Documentos

| Documento | Contenido |
|---|---|
| [BUSQUEDA.md](BUSQUEDA.md) | Entender la consulta y encontrar el archivo: texto, código, imágenes, video, recuerdos vagos, autocompletado, dictado y grafo. |
| [MODELOS.md](MODELOS.md) | Modelos de embeddings y voz por evaluar. |
| [math/README.md](math/README.md) | Fundamentos matemáticos para hacer menos trabajo, con un benchmark sintético. |
| [PRODUCTO.md](PRODUCTO.md) | Rendimiento del sistema completo, hardware, fiabilidad, integridad y validación del producto. |
| [EXPERIMENTOS.md](EXPERIMENTOS.md) | Lista única de experimentos, orden y estado. |

## Cómo se llegó aquí

Decisiones de la sesión del 3-dic-2026, en orden:

1. Buscar modelos más rápidos o precisos que EmbeddingGemma 2.
2. Añadir grafos, autocompletado y dictado.
3. Se consideraron control difuso, ANFIS y algoritmos genéticos. **Descartados:** reglas simples, modelos de coste y cotas demostrables resuelven lo mismo y se pueden verificar.
4. **Scout encuentra, no explica.** Se retiran modelos generativos, RAG y respuestas conversacionales.
5. Ampliar al producto completo: hardware, energía, instalación, fiabilidad, integridad y negocio.

**Estado:** ningún experimento se ha ejecutado en Windows. El único resultado es el benchmark sintético de `math/`.
