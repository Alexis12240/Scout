# Renombrado integrado en el desarrollo principal

El renombrado fisico conserva los vectores completos cuando coinciden la identidad nativa, la revision y todos los fragmentos de texto. Los resultados muestran el nombre y la ruta actuales. La tabla `semantic_document_input` conserva el titulo realmente usado por el modelo; los cambios posteriores de contenido usan esa misma entrada para reutilizar fragmentos sin mezclar titulos. No requiere cambiar el modelo ni reconstruir toda la biblioteca.

Validacion actual: 70 comprobaciones de movimientos y checkpoints, 40 de recuperacion, 27 de cola durable, 25 de seguridad, 25 de pipeline y 2 de retencion. Compilacion Release sin errores ni advertencias.

Prueba WPF con modelo real: archivo de 4 fragmentos; cancelacion despues de guardar 1; renombrado fisico; recuperacion de ese fragmento y exactamente 3 entradas nuevas al modelo. Al completar, la consulta muestra el nombre y la ruta actuales. La siguiente indexacion genera cero fragmentos nuevos. Fueron 18 comprobaciones de integracion, con Rust activo y perfil aislado.

Cada nuevo checkpoint conserva el texto exacto y el titulo usados por el modelo en la misma transaccion que su vector. La transferencia entre rutas es atomica y verifica identidad fisica, revision, acceso, texto por posicion, perfil, dimension y validez numerica. Los checkpoints trasladados no entran en busqueda hasta completar el documento. No se trasladan sobre trabajo existente en el destino.

Evidencia: [movimientos y checkpoints](qa-section1-current/relocation.json) y [cancelacion y reanudacion WPF](qa-section1-current/partial-rename-wpf.json).

Movimientos entre carpetas de C: verificados tambien para directorios completos, con subcarpetas, espacios en las rutas, archivos con el mismo nombre en carpetas diferentes, dos raices seleccionadas y una carpeta hermana de prefijo similar que debe permanecer intacta. Dos documentos completos y uno parcial se trasladan y regresan sin duplicar pertenencia al indice.

Integracion WPF con modelo real: el FileSystemWatcher productivo registra el movimiento de una carpeta y el journal actualiza los nombres sin inyectar rutas manualmente; despues se ejecuta la reconciliacion productiva de contenido. Archivo completo: vectores conservados y reindexacion con cero fragmentos nuevos (18 comprobaciones). Archivo parcial: 1 checkpoint recuperado de 4 fragmentos, exactamente 3 entradas nuevas al modelo y busqueda correcta al completar (20 comprobaciones). No se acredita una latencia maxima ni la interfaz visible bajo carga. La suite independiente del journal paso 19 comprobaciones.

Evidencia adicional: [carpeta con archivo completo](qa-section1-current/folder-move-complete-wpf.json) y [carpeta con archivo parcial](qa-section1-current/folder-move-partial-wpf.json). En esta verificacion solo se ampliaron pruebas y documentacion: los cuatro artefactos publicados coinciden por SHA-256 con Release; no fue necesario sustituir el ejecutable abierto ni tocar archivos personales.

Desarrollo unico: `C:/Work/active/Scout/Scout-dev`. Ejecutable principal: `app/Scout.exe`, actualizado en el mismo lugar. Ya no se generan candidatos numerados. Las carpetas anteriores se conservan como historial y no son versiones activas de este trabajo.

Limites: se reutilizan conjuntos completos y exactos; los checkpoints parciales nuevos se recuperan y solo se calculan los fragmentos restantes. Los checkpoints historicos que no guardaban su entrada exacta no se trasladan automaticamente; pueden necesitar recalculo. Los cruces de volumen no estan acreditados. Las pruebas no acreditan aun toda la primera seccion de la arquitectura ni suspension S0.
