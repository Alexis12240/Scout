# Sesión nativa: comprobación real de aplicación e índice

Fecha: 16 de octubre de 2026. Corpus: `.evaluation/corpus-real-013.json`, huella declarada `21a851269d85bb4bba0ecaa04140ab767879076b06448b5950b030f39409cee4`.

Se ejecutó el modo explícito `Scout.Engine.Checks --real-corpus`, primero en NVIDIA y después en CPU, sin sesiones de modelo simultáneas. Se utilizaron 9 fragmentos reales pertenecientes a los primeros 3 IDs opacos. Los ordinales originales 0, 1 y 188 de cada grupo se conservaron como metadatos de evidencia y se representaron mediante ordinales locales 0–2 en los documentos parciales de prueba. Esto no implica completar los documentos originales.

| Prueba | Resultado | Tiempo total | Documentos/fragmentos/pendientes | Procesos propios terminados |
|---|---|---:|---|---|
| NVIDIA RTX 3060 Laptop | Correcto | 9,429 s | 3 / 9 / 0 | 28840, 13628 |
| CPU | Correcto | 36,865 s | 3 / 9 / 0 | 33604, 13532 |

Ambas pruebas usaron `SemanticEngineSession`, validación de artefactos fijados, checkpoints de `SemanticStore`, commit de los documentos parciales y consulta en español. La consulta devolvió tres IDs pertenecientes al conjunto indexado; se comprobaron puntuaciones finitas. Después se reabrieron tanto la base como una nueva sesión, con idéntico perfil y ruta. Cada prueba confirmó la terminación de sus dos procesos propios.

El perfil real fue v2, con `http-batch=1`, `token-preflight=special-true-reserve8`, dimensión nativa 768 y vectores de índice 256. NVIDIA y CPU devolvieron exactamente el mismo perfil nativo. Las bases respectivas, dentro de carpetas de prueba nuevas, llevan la misma huella de perfil `026000bbd2419b1cd6f9ba06eddd04d1f1e10dce992e0226581666fdec2c3db6` en el nombre `semantic-native-<huella>.sqlite`.

Informes completos sin títulos, texto de corpus ni vectores:

- `.evaluation/session-real-013-nvidia/engine-real-corpus-report.json`
- `.evaluation/session-real-013-cpu/engine-real-corpus-report.json`

Los tiempos incluyen validación, inicialización, indexado de esta muestra, consulta, reapertura de sesión y limpieza. Son comprobaciones estructurales de extremo a extremo, no mediciones aisladas de inferencia ni una validación de relevancia. No hay qrels humanos y no se afirma equivalencia semántica con FP32 ni ahorro energético.

Después se aprobaron 42 comprobaciones simuladas de Engine y 36 de Device. Entre los últimos casos: GPU manual ausente, resolución independiente de campos vacíos, rechazo de fallback para HTTP 400/401/404, fallback permitido para 503 y cancelación sin sustitución de motor. Las compilaciones conservaron el aviso NU1900 de consulta de vulnerabilidades NuGet no disponible; las comprobaciones finalizaron correctamente.
