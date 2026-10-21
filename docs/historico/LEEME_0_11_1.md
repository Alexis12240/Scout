# Scout 0.11.1 · Windows x64

Nueva revisión de búsqueda, visores, navegación interna, almacenamiento, semántica e instalación. Incluye fuentes y ejecutables. El alcance acordado está en `docs/OBJETIVOS_0_11_1.md`; el estado real de pruebas y las limitaciones están en `docs/VALIDACION_0_11_1.md`.

## Actualizar

1. Sal de Scout desde la bandeja; cerrar la ventana solo lo oculta.
2. Extrae el ZIP completo y abre **ScoutSetup-0.11.1.exe**.
3. Conserva la opción inicial **Actualizar solo Scout; conservar semántica sin cambios** si tu entorno ya funciona. No necesita reinstalar CUDA ni descargar otra vez el modelo.
4. CPU/NVIDIA son opciones para preparar o comprobar componentes. Reparar comprueba por separado PyTorch y las bibliotecas para evitar reemplazar un componente sano.

Se conservan preferencias, favoritos, índices, entorno semántico y posiciones de lectura en `%LOCALAPPDATA%\Scout`. La aplicación se instala en `%LOCALAPPDATA%\Programs\Scout`. Los modelos permanecen en la caché de Hugging Face configurada. El instalador sigue sin firma de editor.

## Correcciones de esta revisión

Arranque del índice y accesos en segundo plano; ajustes desde barra vacía; favoritos Fijados/Frecuentes con historial; ficha automática solo en archivos; zoom PDF con Ctrl+rueda y compatibilidad de touchpad; menos coincidencias irrelevantes y desglose individual SQLite/WAL. Páginas internas sin buscador ni pie anterior.

Para continuar con inspección directa en la computadora, ver `docs/CONTINUAR_EN_PC.md`. El borde blanco sigue pendiente de diagnóstico nativo.

## Cambios principales

- Alias de aplicaciones: `vs code`, `vscode`, `pwsh`, etc.; diferencia Visual Studio Code del IDE Visual Studio y admite pequeños errores de escritura. Amplía descubrimiento por App Paths.
- Extensiones parciales `.p`→`.pd`→`.pdf`, sin reextraer documentos para migrar el índice. Llegadas de carpetas completas también incorporan sus descendientes por la vía rápida.
- Seleccionar un archivo muestra una ficha ligera con miniatura, datos y fragmento. Espacio/Ampliar abre el visor ancho dentro de Scout. Volver conserva consulta, selección e instancia del visor.
- PDF: scroll continuo, salto de página, miniaturas/marcadores existentes, tamaño explícito de imagen, cancelación y conservación del raster durante cambios de zoom. Vídeo al ampliar inicia silenciado y se pausa al salir, conservando posición.
- Ajustes, carpetas, favoritos y estado dentro de Scout. Ctrl+K usa un panel interno con filtro por palabras y teclado. Los selectores de archivo/carpeta siguen siendo del sistema.
- Tema de pestañas coherente, aparición breve, mascota con mirada más visible, ojos alargados y saludo. Respeta animaciones reducidas; el icono de Windows permanece estático.
- Almacenamiento muestra aplicación, entorno, modelos, índices con WAL y cachés. Presenta la caché compartida de Hugging Face aparte. Es una medición de tamaños lógicos, no del espacio físico asignado ni de todos los runtimes compartidos del sistema.
- Documentos largos: primera tanda de 30 fragmentos de texto, después otros archivos y finalmente continuación. Los avances se conservan; el documento se publica por significado al completar su guardado atómico. No equivale a 30 páginas y no amplía el límite de extracción PDF de 500 páginas.
- Semántica mantiene modelo, revisión, FP32 y 256 dimensiones. Reutiliza contenido idéntico, prepara la siguiente lectura y evita cargar todos los fragmentos de texto en cada consulta vectorial. Modo Equilibrado solicita lotes mayores; CUDA intenta hasta cuatro textos y reduce a dos/uno ante falta de memoria. Económico mantiene una solicitud por vez.
- Asistente con etapas y reparación por componente, sin abrir el VBS del preparador en el flujo normal.

## Lo que debes probar en Windows

Compilar no demuestra el aspecto final: transparencias, borde superior, monitores, iconos anclados, tecla Windows, PDF nativo, códecs y CUDA requieren pruebas reales. No se promete que un archivo nuevo tenga embeddings inmediatamente: aparece por nombre primero; la tarea semántica se inicia/reanuda con su acción.

El backend nativo llama.cpp cuantizado sigue en evaluación: no se cambia automáticamente ni se mezclan sus vectores con el índice FP32. Tampoco se incorpora todavía semántica de imágenes/audio/vídeo u OCR. Google se mantiene integrado; su inicio de sesión puede requerir el navegador habitual por restricciones del proveedor.

## Compilar

.NET SDK 10: `COMPILAR.ps1`. NSIS 3: `COMPILAR_INSTALADOR.ps1`. Los archivos CMD/VBS son alternativas técnicas, no el camino del asistente principal. Dependencias y licencias en `docs/DEPENDENCIAS.md` y `docs/licenses`.
