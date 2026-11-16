# Validación vigente: Scout0.10

Consulta `VALIDACION_0_10.md` y `OBJETIVOS_0_10.md`. A continuación se conserva historial de entregas anteriores.

---

# Scout 0.9 · validación vigente

Consulta `VALIDACION_0_9.md` y `OBJETIVOS_0_9.md` para esta entrega. Lo que sigue es historial; sus límites y cifras corresponden a versiones anteriores.

---

# Scout 0.8 · validación

81 pruebas del núcleo, 25 del instalador y 8 de capacidades de dispositivo simuladas. Integración real en CPU aprobada. WPF, GPU y Windows.Data.Pdf pendientes de validación nativa. Véase CAMBIOS_0_8.md.

## Antecedentes

# Scout 0.7 · validación

71 comprobaciones del núcleo y 21 del instalador aprobadas. Compilación/publicación WPF win-x64 aprobadas. Detección con Shell, WPF, cristal y teclado: validación nativa pendiente en Windows. Véase CAMBIOS_0_7.md.

## Antecedente 0.6

# Scout 0.6 · validación integrada

- Compilación WPF win-x64: aprobada, sin errores ni advertencias.
- 65 comprobaciones del núcleo aprobadas. Nuevas: pulsación de Windows frente a repeticiones/modificadores/Win+E/ratón/dos teclas Windows/restablecimiento al cambiar sesión, validación de alias y conflictos de favoritos, persistencia de ajustes, checkpoints de embeddings entre reaperturas, aislamiento por firma/perfil, limpieza al quitar raíces, catálogo de Windows, coincidencias aproximadas y exclusión/reincorporación de carpetas sin borrar archivos.
- Integración real C# → Python → EmbeddingGemma 2 → SQLite → consulta: aprobada de nuevo. Los mensajes de progreso intercalados no rompen el protocolo JSON. Modelo/revisión/dimensiones verificados; sin vectores simulados. Muestra de tres documentos sintéticos en español: similitudes 0.71261 / 0.54205 / 0.51202, documento correcto en primer lugar. Carga/codificación con caché preparada: 13.25 s; consulta siguiente: 135 ms. Son mediciones de Linux/esta muestra, no una predicción para Windows.
- SVG/XAML de la aplicación y XAML embebido del instalador: XML bien formado; recursos compilados. Lámina de identidad inspeccionada.
- Sintaxis del worker Python compilada. No se ejecutaron Windows Script Host, Windows PowerShell 5.1 ni el asistente WPF en este entorno.

## Pendiente de prueba nativa

No hay ejecución de WPF/Win32 en este entorno Linux. Deben probarse los paneles/diálogos, foco de favoritos, registro/rollback real de atajos, tecla Windows y combos frente a Inicio, coexistencia con otros remapeadores, inicio automático, varios monitores/DPI, transparencia visible, árbol WMI de Python, reproducción/códecs de vídeo y asistente gráfico. Que la máquina de estados pase pruebas no verifica la interceptación real del sistema; la opción de Windows permanece experimental y desactivada por defecto.

El instalador gráfico usa Windows PowerShell/WPF y un lanzador VBS, no un MSI/MSIX firmado. La barra representa seis etapas, no bytes de descargas. Durante instaladores de dependencias no se ofrece cancelación forzada. SmartScreen y políticas de Script Host pueden seguir interviniendo. Alternativa técnica incluida.

PDF/DOCX/ODT se previsualizan como texto extraído, sin vista gráfica de páginas. Vídeo/audio depende de los códecs presentes y no se analiza semánticamente. Los alias y atajos no ejecutan scripts introducidos como texto: abren destinos/comandos configurados. Las estimaciones semánticas son aproximadas y los resultados parciales solo publican documentos completos.

Cristal se ha ajustado en la integración de WindowChrome y tintado, pero no se afirma que ya se vea correctamente en el equipo del usuario hasta probarlo. El diagnóstico distingue fondo sólido y efecto solicitado; no infiere apariencia por un HRESULT exitoso.

Los resultados de validación anteriores se conservan como historial a continuación.

---

# Scout 0.5 · validación de la revisión

Compilación WPF: aprobada sin errores ni advertencias. Las 44 comprobaciones del núcleo vuelven a pasar. El backend semántico no se ha modificado ni se repite su prueba de inferencia; se conservan los resultados previos a continuación.

Se validó la estructura de recursos SVG/XAML y se inspeccionó la lámina de las dos nuevas variantes del destello. Se corrigió el origen de trazados relativos al agrupar los SVG de Lucide/Tabler. Los iconos de menú incluyen sus SVG fuente y licencia.

No se ejecuta WPF/PowerShell/DWM en este entorno Linux. La detección/inicio real de pwsh en el equipo Windows, su perfil de inicio, los nuevos paneles (foco/clic fuera/teclado/DPI) y el efecto Acrylic necesitan prueba en Windows. No se afirma que se haya alcanzado paridad visual con Raycast. Cristal queda desactivado por defecto.

---

# Parche Scout 0.4.1 · 15 de octubre de 2026 UTC

Compilación WPF win-x64: aprobada, cero errores y advertencias. Se repiten las 44 comprobaciones del núcleo y pasan. La nueva comprobación por archivo importa correctamente torch/torchvision/Sentence Transformers/Transformers/Pillow y el procesador EmbeddingGemma 2 en el entorno CPU Linux, sin descargar ni cargar pesos. El error aportado por el usuario muestra una pérdida de comillas en la antigua comprobación `python -c`; ese comando ya no se utiliza para comprobar dependencias.

No se ejecuta Windows PowerShell 5.1 ni WPF en este entorno. Quedan por validar en Windows la ejecución del CMD/PS1 corregido y el menú de bandeja (apertura con ventana oculta, foco, Escape, clic fuera, varios monitores). La prueba real del modelo de 0.4 se conserva abajo; no se repite porque no cambió el backend.

El ejecutable continúa sin firma digital; SmartScreen puede seguir mostrando el aviso de editor desconocido. Windows sola no se intercepta en 0.4.1; la especificación está en INICIO_PROPUESTA.md.

---

# Validación de Scout 0.4

Construcción: 14 de octubre de 2026, .NET SDK 10.0.402, Linux x64, destino net10.0-windows/win-x64 dependiente de Desktop Runtime 10.

## Resultado

- Compilación/publicación WPF: aprobada sin errores ni advertencias.
- Núcleo: 44 comprobaciones aprobadas. Incluyen indexación, extracción PDF/DOCX, filtros, cambios/borrados, compatibilidad de ajustes, clasificación de apps y atajos. Las nuevas comprueban fragmentación solapada, normalización, aislamiento entre perfiles de modelo, filtrado por raíz, invalidación al cambiar documento, rechazo de vectores inválidos antes de modificar el índice y eliminación de fragmentos al borrar documentos.
- Integración semántica real: aprobada sobre CPU Linux/Python 3.12. C# inicia el proceso Python, verifica modelo/revisión/dimensiones, recibe embeddings reales, escribe SQLite y recupera el documento correcto. No se ha utilizado un modelo alternativo ni vectores simulados.
- Modelo: google/embeddinggemma-2 @ 914f7f89142e33e77833254d9c9b90c3cef7303b, model_type embedding_gemma2, codificadores vision/audio desactivados, float32, 256 dimensiones normalizadas.
- Prueba con tres documentos sintéticos en español (protección térmica, riego y factura), consulta «Dónde se interrumpe la energía por sobrecalentamiento»: similitudes 0.71261 / 0.54205 / 0.51202; el primer resultado fue el documento de protección térmica. No es una evaluación exhaustiva de relevancia.
- Medición de la ejecución con caché preparada: 10.21 s para cargar modelo y codificar los tres documentos; 95 ms para la siguiente consulta con el modelo cargado. Primera ejecución observada: 24.73 s para los documentos, incluida preparación inicial. Estos tiempos describen este entorno y esta muestra pequeña; no predicen un portátil Windows ni una colección completa.
- Se comprobó que los índices oficiales CPU de PyTorch ofrecen las ruedas cp312/win_amd64 de torch 2.14.1 y torchvision 0.29.1. No se ejecutó el instalador en Windows.

## Pendiente de validar en Windows

No se ejecuta WPF en este entorno. Deben probarse el aspecto real, bandeja, cambios de iconos, extracción Shell/COM, barrita de app abierta, activación de ventanas, atajo, WebView2 y acciones físicas del sistema. No se afirma paridad visual/comportamental con Raycast.

El emparejamiento de apps se basa en ejecutables de ventanas visibles y accesos .lnk resueltos. Puede omitir apps Store, accesos intermediarios y procesos inaccesibles. Se muestra un indicador solo cuando se encuentra una coincidencia por ruta; no se inventa por nombre.

Windows sola no está implementada como reemplazo de Inicio. Sigue disponible la configuración de combinaciones.

Los iconos propios añadidos por Scout no llevan fondo en filas de apps/archivos. Si el activo original contiene un recuadro, este permanece; puede sustituirse por PNG/ICO.

## Límites semánticos

Módulo opcional, con instalación y carga diferidas. No usa GPU ni servidores de inferencia; las descargas iniciales sí requieren red. El consumo de RAM de PyTorch y el codificador no es nulo. Se puede liberar explícitamente y se descarga de memoria tras tres minutos inactivo.

La comparación vectorial es exacta y lineal, sin ANN. Actualización manual incremental sobre el texto que ya extrae Scout; sin OCR, imágenes ni audio. Respeta los límites de extracción y carpetas seleccionadas. Los documentos modificados en el índice léxico se ocultan de resultados semánticos hasta actualizar sus embeddings.
