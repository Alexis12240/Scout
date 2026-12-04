# Comprensión y recuperación

Cómo convertir una petición vaga en el archivo correcto, sin generar texto.

## 1. Interpretar la consulta

Separar lo explícito de lo incierto. La consulta se descompone en tipo de archivo, fechas, carpeta, entidades, conceptos, relaciones y negaciones, y se conserva la original.

- **Restricciones explícitas** («PDF», «de 2023») filtran.
- **Pistas inciertas** («hace unos años», «creo que era azul») solo ordenan; nunca descartan.

Primero reglas y diccionarios ES-MX/EN-US (alias, `camelCase`/`snake_case`, unidades, abreviaturas). Un clasificador pequeño solo si las reglas no alcanzan.

> «el código del Arduino donde ajusté el PID la semana pasada» → código (`.ino`/`.cpp`/`.h`), Arduino, PID, fecha aproximada.

## 2. Recuperación híbrida

Varias fuentes de candidatos, una fusión y un reordenamiento solo cuando haga falta.

| Fuente | Qué aporta |
|---|---|
| Léxica | Exacta, prefijo, fuzzy (SymSpell/Levenshtein), FTS5/BM25 con alias e identificadores expandidos. |
| Dispersa por conceptos | Listas invertidas de conceptos con peso; el coste depende de las listas visitadas, no de N×d. |
| Densa | Embeddings del perfil activo. Nunca se mezclan espacios de modelos distintos. |

- **Fusión:** el RRF actual es la línea base. Comparar con cobertura ponderada y regresión logística calibrada.
- **Cobertura:** `C = Σ wᵢ · maxⱼ mᵢⱼ / Σ wᵢ`. La evidencia que falta cuenta como desconocida, no como negativa.
- **Reordenamiento:** solo para candidatos ambiguos y con presupuesto, con MaxSim estilo ColBERT o un cross-encoder pequeño.

## 3. Código

Se analiza sin ejecutarlo. Se fragmenta por símbolo con Tree-sitter y se indexan identificadores normalizados, imports, llamadas y flujo de datos cuando se pueden resolver.

> «código que obtiene velocidad a partir de un encoder» → buscar el flujo conteo/tiempo → diferencia → escala, no solo la palabra «velocidad».

Comparar léxico, embedding estático de código (Blink-code-16M), embedding contextual e híbrido estructural en Arduino/C++, Rust, C#, Python, MATLAB y LaTeX.

*Embeddings vs. Grep* (2026) muestra a BM25 igualando a la búsqueda densa en código Python, pero ampliando las consultas con identificadores generados por un LLM. Aquí esa ampliación tiene que ser determinista: diccionario y análisis del propio código.

## 4. Imágenes, documentos y video

- **Documentos:** texto extraído, OCR para escaneos y páginas como imagen para planos, diagramas y tablas.
- **Video:** cambios de escena, muestreo de respaldo para no perder eventos cortos y transcripción. Cada registro guarda archivo, intervalo, frame, revisión del modelo y confianza. Se puntúa cada frame, se agrega por video y solo se refinan los mejores.
- **Escala:** 10 min a 30 fps son 18,000 frames; uno cada 5 s son 120 embeddings. Son menos embeddings, no una decodificación 150× más rápida.
- **Negación y relaciones** («laguna rodeada de árboles, no mar») se prueban de forma explícita: la similitud coseno no las resuelve.

## 5. Recuerdos vagos

> «un trabajo de la escuela de hace unos años, portada azul, una gráfica de un motor, creo que PDF»

Cada pista es evidencia suave: `puntuación = log prior + Σ pesos · log razón de verosimilitud`, calibrada y sin suponer que las señales son independientes. La fecha es una distribución amplia, no un filtro, y una señal ausente es neutra. Si sigue habiendo ambigüedad, se muestran varias opciones con la evidencia real de cada una.

## 6. Autocompletado

Sugerencias desde el primer carácter: nombres, rutas, apps, comandos, búsquedas previas y conceptos.

- FST/trie, prefijos FTS5, fuzzy e historial. Ningún Transformer por tecla.
- Texto fantasma: Tab acepta (no ejecuta), Esc descarta, flechas eligen.
- Caché de prefijos, cancelación de búsquedas obsoletas y resultados estables.

## 7. Dictado

Es una forma de escribir la búsqueda, no un asistente de voz.

Micrófono (WASAPI) → detección de voz → transcripción parcial que va actualizando la búsqueda → texto final editable. Los nombres del índice (Arduino, ESP32, TeXSync…) sirven como hotwords, sin autocorrección irreversible. Se activa con botón o atajo; nunca hay escucha permanente ni se guarda audio por defecto. Antecedente: [INVESTIGACION_VOZ_PROCESOS_2026-11-15.md](../../INVESTIGACION_VOZ_PROCESOS_2026-11-15.md).

## 8. Grafo local

- **Contexto:** nodos (archivo, fragmento, carpeta, app, proyecto, concepto, repositorio, sesión) y aristas tipadas (`pertenece_a`, `referencia_a`, `importa_a`, `abierto_con`, `version_de`, `similar_a`) con procedencia, peso y caducidad, en tablas SQLite. La expansión es acotada (1–2 saltos o PageRank personalizado local) para casos como «lo de mi residencia».
- **Uso:** coapertura y transiciones entre archivos y apps. Opt-in, local y borrable; sugiere, nunca abre nada solo.
- El grafo es evidencia suave: no elimina resultados y respeta permisos en cada salto.

## Metas iniciales (por validar)

| Etapa | Meta |
|---|---|
| Prefijo / autocompletado | 5–10 ms |
| Primera etapa | p95 < 100 ms (meta vigente de Scout) |
| Semántica en caliente | p95 50–150 ms |
| Consulta compleja | 300–500 ms |
| Primer parcial de voz | 100–500 ms |
