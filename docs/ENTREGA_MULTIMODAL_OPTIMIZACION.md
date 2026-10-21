# Entrega conjunta de multimodalidad y optimización

Actualización de planificación y progreso: [porcentajes e indexación automática por lotes](VALIDACION_INDEXACION_AUTOMATICA.md).
Estado actual: sección 1 reabierta tras las capturas y la reproducción en la biblioteca personal. [Búsqueda real y vista previa](VALIDACION_BUSQUEDA_REAL_Y_PREVIA.md) sustituye el dictamen de cierre anterior; sus pruebas aisladas se conservan como evidencia histórica.
Decisión del usuario: 18 de octubre de 2026, America/Cancun. Sustituye la propuesta de entregar por separado OCR, audio, video y optimización. Se trabaja solo con el agente principal y sobre el ejecutable canónico `app/Scout.exe`.

El usuario informa varios días de uso útil y estable, como reemplazo de Raycast. Esa experiencia se conserva como evidencia de uso cotidiano. La prueba formal de resistencia prolongada permanece reservada y no es un bloqueo previo para el trabajo multimedia.

## Implementación y aceptación actual

La integración nativa conjunta ya está implementada y publicada en `app/Scout.exe`: imagen, páginas PDF, audio directo y frames/video, con caché, cola durable, cobertura e integración en búsquedas. Véase [validación y límites reales](VALIDACION_MULTIMODAL_NATIVA.md). La evaluación INT8 sobre 295.932 vectores aconseja conservar float32. La muestra aprobada no equivale a la aceptación completa de todos los requisitos ni del corpus personal.

## Alcance de una sola entrega funcional

| Área | Resultado que se debe integrar |
|---|---|
| Imágenes | OCR y recuperación por contenido visual, incluso cuando la imagen carece de texto. Separar la evidencia OCR de la visual. |
| PDFs | Texto digital, OCR selectivo en páginas que lo necesiten y contenido visual de páginas; conservar página, cobertura y procedencia. |
| Audio | Embeddings directos de audio con EmbeddingGemma 2, segmentos temporales y tratamiento comprobado de voz en español/inglés, silencio, ruido y sonidos sin voz. La transcripción literal es un canal complementario, no un requisito previo para recuperar audio por significado. |
| Video | Embeddings de frames y de ventanas de audio con el mismo EmbeddingGemma 2, muestreo visual acotado y búsqueda de escenas con tiempos. Registrar qué intervalos fueron examinados; conservar por separado cualquier transcripción complementaria. |
| Búsqueda | Una experiencia de consulta que combine archivos, texto, OCR, voz y resultados visuales. Acceso al archivo original y evidencia que permita localizar el acierto. |
| Trabajo en segundo plano | Cola durable común, cancelación, pausa, reanudación, revisión del archivo antes de publicar y prioridades para conservar la respuesta del buscador. |
| Recursos y optimización | Admisión conjunta de decodificación/modelos, CPU/GPU y RAM/VRAM; lotes ajustados a tokens y bytes, caché por entrada exacta y perfil, reutilización y liberación de motores inactivos. Medir extracción, inferencia y recuperación por separado. |
| Almacenamiento y recuperación | Evaluar vectores INT8 con contrato y pruebas de pérdida de calidad frente a float32; conservar los perfiles compatibles. Evaluar aceleración del catálogo nativo y de la recuperación según sus mediciones. ANN no sustituye la optimización de inferencia. |
| Interfaz | Estado y progreso de los canales, cobertura y fallos observables; búsquedas disponibles durante el trabajo y una sola aplicación publicada. |

La implementación interna puede hacerse en el orden que exijan sus dependencias. No se presentará un canal aislado como entrega multimedia completa ni se publicarán candidatas independientes por cada componente.

## Diagnóstico histórico al fijar el alcance

Existe OCR de Windows aislado mediante `MediaOcrWorker`, con evidencia de páginas/regiones. OCR está desactivado en la configuración habitual. El adaptador local ASR dispone de contratos y timestamps, pero no hay whisper-cli ni pesos ASR configurados. FFmpeg está instalado; su mera presencia en PATH no sustituye la verificación del artefacto que se emplee.

Corrección del diagnóstico inicial: el modelo es **EmbeddingGemma 2 y sí es multimodal**. Scout utiliza su componente textual Q8 mediante llama.cpp; el adaptador nativo actual no carga el proyector ni envía entradas de imagen/audio. La ruta alternativa Python desactiva explícitamente los encoders visual y de audio; eso tampoco es una limitación del modelo. Al fijar este alcance faltaba instalar el proyector emparejado e integrar las entradas nativas y los lectores de medios; esa integración se documenta ahora en la validación enlazada arriba. Recuperar audio por significado no equivale a generar una transcripción literal. No se modificaron preferencias ni se descargaron pesos al revisar esta decisión.

La base seleccionada para la integración es **el mismo EmbeddingGemma 2 con llama.cpp**, añadiendo sus encoders mediante el proyector multimodal. La [documentación oficial](https://ai.google.dev/gemma/docs/embeddinggemma/multimodal-embeddinggemma-with-sentence-transformers) confirma texto, imágenes, audio y video en un espacio compartido. No se exige otro modelo semántico para cada modalidad. OCR y ASR pueden complementar la búsqueda exacta y las transcripciones.

Se revisó el código de [DigUp](https://github.com/ARahim3/DigUp) en el commit `7db9537712995d14e50e0e44baa00f721b98f1c6`, incluyendo runtime, artefactos, indexador, lectores portables y pruebas de vectores. Su manifiesto fija el mismo GGUF textual que Scout (SHA256 `2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135`) y el proyector `mmproj-embeddinggemma-2-Q8_0.gguf` (554 821 024 bytes; SHA256 `c4a8a52691ecef40618438928bdf9e68379b854e24166f292592353db0aab64f`). DigUp dispone de Windows/Linux beta y macOS; su implementación es una referencia técnica, no una prueba de que Scout ya funcione con esos canales. La revisión detallada y el manifiesto de fuentes están en `.evaluation/digup-reference-current/`.

## Contratos que debe respetar la integración

Se prioriza un espacio multimodal compartido de EmbeddingGemma 2. Los espacios vectoriales de modelos distintos no se comparan entre sí. La compatibilidad requiere comprobar artefactos, prompts, preprocesamiento, pooling, dimensión y normalización, no solo el nombre del modelo. DigUp guarda 768 dimensiones; Scout usa las primeras 256 renormalizadas. Deben verificarse las salidas reales y la calidad cruzada en ese contrato antes de mezclar nuevos vectores con los guardados. El perfil textual sigue siendo reutilizable cuando su contrato y entrada exacta no hayan cambiado; una incompatibilidad exige un perfil separado y una migración explícita, sin borrar el índice existente.

Cada derivado debe identificar archivo/revisión, modelo y hash de artefactos, canal y coordenadas de evidencia. Los límites de tamaño, páginas, frames y tiempo deben producir cobertura explícita. Una descripción visual o transcripción automática no se convierte en medición física, identificación certificada ni evidencia de regiones no procesadas.

Los trabajos comparten un presupuesto de recursos y una política de prioridad, sin suponer que mantener todos los modelos cargados o usar todos los dispositivos simultáneamente mejore el rendimiento. Las decisiones deben sustentarse en mediciones del equipo y pruebas de interacción.

## Aceptación conjunta

La entrega debe comprobarse con motores reales y un conjunto mixto: imagen sin texto, imagen con texto, PDF digital/escaneado/mixto, audio español/inglés/silencio y video con información visual diferente de su audio. Se deben verificar consultas por cada canal y la fusión entre ellos, preservando regiones, páginas e intervalos.

La misma ejecución debe comprobar búsquedas durante indexación, presupuestos de recursos, cancelación, cierre/reapertura y continuación de trabajo confirmado. La optimización se acepta con tiempos y memoria por etapa, junto con comparaciones de relevancia; no solo con una compilación correcta o con fixtures que simulen al modelo.

Se actualizará la matriz de la sección 1 con los resultados y límites reales de esa entrega. El PDF original permanece como fuente histórica y no se reescribe para aparentar requisitos terminados.
