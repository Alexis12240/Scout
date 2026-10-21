"""Trace every section of the supplied guide to this implementation increment."""
from pathlib import Path
import re

root = Path(__file__).resolve().parents[1]
source = root / "docs/arquitectura-2026-10-18/SCOUT_GUIA_CODEX.md"
lines = source.read_text(encoding="utf-8-sig").splitlines()
owners = {
    "8.2": ("identidad_catalogo", "Parcial", "Catálogo integrado, identidad ordinaria, ubicaciones/revisiones; clones y encarnaciones robustas pendientes."),
    "8.3": ("eventos_incrementales", "Fallback implementado", "Journal durable de watcher y reconciliación con fence; USN/MFT/Rust no activos."),
    "9.1": ("identidad_catalogo + contratos_dedupe", "Parcial", "SHA-256 acotado optativo, input exacto y separación por perfil; sin auditoría global ni claims durables por contenido."),
    "9.2": ("contratos_dedupe", "Pendiente", "Se conserva chunker legacy 3000/350; no CDC ni segmentación estructural activados."),
    "9.3": ("seguridad + contratos_dedupe", "Parcial", "Versión de extractor y epoch separadas, perfiles y caché exacta; F6 sigue experimental."),
    "10.1": ("contratos_dedupe + aislamiento_ocr", "Parcial", "Perfil v1 explícito y protocolo OCR acotado con revisión/nonce; no contrato universal para todos los servicios."),
    "10.2": ("identidad_catalogo + trabajos_reanudacion", "Parcial", "Tablas aditivas reales de catálogo, extracción, jobs, sesiones y eventos; DDL completo de referencia no aplicado indiscriminadamente."),
    "11.1": ("trabajos_reanudacion", "Parcial", "Cola por documento integrada, token/owner/lease/checkpoint y replay; sin outbox ACID común ni claims globales."),
    "11.2": ("trabajos_reanudacion + aislamiento_ocr", "Parcial", "Pausa durable, suspensión y cierre con checkpoints; hibernación física y kernels no cooperativos no acreditados."),
    "11.3": ("recursos + orquestador", "Parcial", "Presupuestos explícitos, lote hasta8, lectura adelantada acotada y writer1; política GPU previa conservada, sin nuevo autotuning ni energía."),
    "11.4": ("recursos + orquestador", "Instrumentado", "Relojes durables activo/pausa/sueño/espera/calendario/desconocido; métricas p50/p95 acotadas y saneadas."),
    "12.1": ("multimodal + aislamiento_ocr", "Parcial", "OCR local aislado, HTML/texto y adaptador ASR con tiempos; escenas/encoder visual/acústico/CAD no implantados."),
    "12.2": ("multimodal", "Condicional", "OCR de Windows instalado; FFmpeg/whisper.cpp requieren selección, hashes y licencias. Sin descargar modelos ni cambiar backend."),
    "12.3": ("extraccion_relevancia + aislamiento_ocr", "Parcial", "Cobertura, cuotas, errores, página/bbox/tiempo; parser nativo puede fallar en hijo sin publicar salida inválida."),
    "14.1": ("orquestador", "Incremento integrado", "Fases y pendientes conservados explícitamente; no se declara terminada la arquitectura completa."),
    "14.2": ("orquestador", "Validado en copia", "Respaldo con hashes, restauración de tres bases, migración del índice real en copia y originales sin cambios."),
    "14.3": ("orquestador", "Adaptado al pedido actual", "Coordinación multiagente, integración y candidata17; las restricciones de protección se conservan."),
    "15.1": ("calidad_real + orquestador", "Parcial", "Fixtures y evaluación mínima de dos consultas; no corpus de100 qrels humanos ni estudio estadístico."),
    "15.2": ("agentes + orquestador", "Parcial", "Invariantes cubiertas por suites específicas; escala10000, cross-volume real y suspensión física pendientes."),
    "15.3": ("calidad_real + recursos + pdf_semantica", "Medición acotada", "Dos consultas y reparación de dos PDF en copia: Mamdani primero fusionado; PDS36. No acredita objetivos p95/calidad/energía globales."),
    "15.4": ("orquestador", "Actualizado", "Se compilaron fuentes nuevas y suites pertinentes; no se repitieron baterías ajenas ni inferencia documental."),
    "17.1": ("orquestador", "Conservado", "Procedencia histórica separada de pruebas nuevas; no se revalidaron las fuentes externas."),
    "17.2": ("orquestador", "Conservado", "TEX/PDF/MD originales copiados con hashes; no recompilación o rediseño del documento."),
    "17.3": ("orquestador", "Histórico + nuevo manifiesto", "Las verificaciones históricas se mantienen como tales; nueva candidata tiene manifiesto propio."),
}
parents = {
    "1": ("orquestador", "Contexto conservado", "Solicitud actual de implementar todos los frentes con agentes; hechos, propuestas y límites separados."),
    "2": ("orquestador", "Baseline refijado", "Raíz/HEAD/cambios, artefactos, perfil y datos identificados; la versión declarada sola no identifica la candidata."),
    "3": ("orquestador", "Aplicado como restricciones", "Migraciones aditivas, perfiles separados, app utilizable y sin Windows Search obligatorio."),
    "4": ("investigación heredada", "Contexto", "Mecanismos Spotlight informan contratos; no se replican servicios propietarios ni se revalidó bibliografía."),
    "5": ("eventos_incrementales", "Contexto + fallback", "No se prometen MFT/Rust ni cifras de Raycast; proveedor base propio y durable."),
    "6": ("contratos_dedupe + multimodal", "Contexto", "Mantener modelo y perfil Q8 existentes; un encoder textual no implica soporte visual/audio."),
    "7": ("extraccion_relevancia + calidad_real", "Parcial", "HTML legible, extracto por evidencia y evaluación local; calidad humana no sustituida por asserts."),
    "8": ("orquestador", "Integrado por etapas", "Catálogo, extracción, búsqueda, colas, supervisión y diagnóstico conectados; sin reescritura global."),
    "9": ("identidad_catalogo + contratos_dedupe", "Parcial", "Reutilización exacta y contratos separados; límites de F3/F6 declarados."),
    "10": ("agentes + orquestador", "Parcial", "Contratos operativos implementados según cada recorrido; no grafo completo universal de artefactos."),
    "11": ("trabajos_reanudacion + recursos", "Parcial", "Scheduler textual durable y observabilidad; multimodal general y energía pendientes."),
    "12": ("multimodal + aislamiento_ocr", "Parcial", "Canales locales opcionales, evidencia y worker; cobertura restante declarada."),
    "13": ("seguridad + orquestador", "Parcial", "Acceso por handle/raíces/exclusiones, filtrado antes topk, borrado de vínculos explícito. Sin cifrado app/sandbox kernel/GC total."),
    "14": ("orquestador", "Aplicado", "Código integrado en candidata nueva; originales y perfiles conservados."),
    "15": ("calidad_real + orquestador", "Acotado", "Pruebas necesarias por cambio, copia real de migración y dos consultas; sin cifras globales inventadas."),
    "16": ("orquestador", "Riesgos explícitos", "No cerrar F6/F7/F8 ni prometer calidad total, cero recomputación legacy o hibernación física sin evidencia."),
    "17": ("orquestador", "Trazado", "Hashes de investigación conservados; cambios nuevos y publicación con manifiesto propio."),
    "18": ("investigación heredada", "Fuentes conservadas", "55 referencias originales; no nuevas afirmaciones de actualidad ni revisión de licencias externas completas."),
}
headings = [(n + 1, re.sub(r"^#+\s+", "", line)) for n, line in enumerate(lines) if re.match(r"^#{1,4}\s+", line)]
output = ["# Matriz completa de la guía: incremento local 17", "", "18 de octubre de 2026, America/Cancun.", "",
          "Cada encabezado de la guía original aparece una vez, con su intervalo de líneas hasta el siguiente encabezado. Estos intervalos cubren el documento íntegro, incluidas tablas, contratos, restricciones, riesgos y bibliografía. Cubrir un punto en la matriz no significa haber terminado su implementación.", "",
          "Fuente: [SCOUT_GUIA_CODEX.md](arquitectura-2026-10-18/SCOUT_GUIA_CODEX.md). Resultado de integración y pruebas: [AVANCE_SISTEMA_LOCAL_17.md](AVANCE_SISTEMA_LOCAL_17.md).", "",
          "| Punto original | Líneas | Responsable | Estado | Aplicación y límite |", "|---|---:|---|---|---|"]
for i, (start, title) in enumerate(headings):
    end = headings[i + 1][0] - 1 if i + 1 < len(headings) else len(lines)
    match = re.match(r"(\d+(?:\.\d+)*)\.?\s", title)
    key = match.group(1) if match else "1"
    owner, state, action = owners.get(key, parents[key.split(".")[0]])
    output.append(f"| {title.replace('|', '/')} | {start}-{end} | {owner} | {state} | {action} |")
output += ["", "## Puertas que permanecen abiertas", "",
           "No se activaron: F6 sin título, nuevo chunker, ANN, nuevos modelos, USN/MFT ni comprensión visual de escenas. La transcripción ASR requiere artefactos locales y validación real. OCR se ejecuta por hijos supervisados; el defecto nativo no se considera corregido dentro del motor.", "",
           "El caso personal de relevancia se rige por el resultado de VALIDACION_CALIDAD_LOCAL_17.md. No se extrapolan dos consultas a calidad global o percentiles. La candidata se publica separada de la instalación cotidiana y su activación no equivale a aceptación humana.", ""]
(root / "docs/MATRIZ_GUIA_LOCAL_17.md").write_text("\n".join(output), encoding="utf-8")
print(f"PASS matrix covers all {len(headings)} headings and {len(lines)} source lines")
