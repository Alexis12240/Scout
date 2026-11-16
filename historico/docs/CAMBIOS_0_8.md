# Scout 0.8 · cambios y límites

Véase LEEME.md para comportamiento e instalación. El paquete conserva el modelo y los datos existentes; añade PDF nativo con localización de evidencia, ruta CUDA NVIDIA opcional y comprobada al instalar en el equipo destino, sugerencias de favoritos locales y correcciones de marco, contraste, ETA y acciones.

## Evidencia de las capturas

Scout: 17,904 archivos / 286,782 fragmentos en la tarea. DigUp: 3,021 archivos seleccionados. No son porcentajes ni cargas comparables. Además el motor actual de Scout era PyTorch CPU/FP32, mientras DigUp documenta llama.cpp cuantizado. La estimación antigua usaba el componente hh de TimeSpan y ocultaba los días. Se cambió por una duración explícita.

La captura de «una captura de error» en Scout muestra una búsqueda textual de Todo, no los resultados de una consulta del modelo. Para buscar por relación usa el modo Semántica y Enter. La indexación actual de Scout es textual: no equivale a la indexación visual/audio de DigUp. Ver imágenes/vídeos no significa que el índice ya comprenda su contenido visual.

## Validación y riesgos

- Compilación/publicación de WPF win-x64 con Windows SDK .NET y WinRT: aprobada.
- Núcleo: 81 comprobaciones. Nuevas cubren duración superior a 24 h, sugerencias repetidas/exclusión de comandos/ocultadas/fijadas, búsqueda de acciones, PDF sintético de tres páginas, coordenadas dentro de página y ausencia de resaltados inventados.
- Instalador: 25 comprobaciones PowerShell 7.4.6 en Linux, incluyendo coordinador de GPU como fixture; no se instaló CUDA ni se ejecutó el asistente nativo aquí.
- Dispositivo: 8 pruebas de selección/fallback con capacidades y error GPU simulados. No son ejecución ni benchmark CUDA real.
- Integración real C# → Python → EmbeddingGemma 2 → SQLite en CPU: aprobada. Carga+documentos 12.31 s con caché, consulta siguiente 118 ms, tres documentos sintéticos. Similitudes 0.71261 / 0.54205 / 0.51202. No predice rendimiento en Windows.
- El renderizado real Windows.Data.Pdf, alineación de resaltados en PDF rotados/complejos, rendimiento CUDA, driver/VRAM, marco y foco de popup necesitan verificación nativa. Los PDF escaneados no reciben OCR nuevo. Una coincidencia semántica es un fragmento recuperado, no una explicación causal generada por el modelo.

## Referencias

https://pytorch.org/get-started/locally/
https://download.pytorch.org/whl/cu130/torch/ (verificada rueda 2.14.1, cp312, win_amd64)
https://learn.microsoft.com/en-us/uwp/api/windows.data.pdf.pdfpage.rendertostreamasync
https://sbert.net/docs/package_reference/sentence_transformer/model.html
