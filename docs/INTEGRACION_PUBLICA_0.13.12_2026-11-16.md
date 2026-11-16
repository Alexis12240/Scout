# Scout 0.13.12 — arranque, rendimiento y distribucion

Implementacion conectada a produccion:
- Una tarea de inicio por usuario/perfil; elimina solamente la entrada Run reconocida despues de verificar la tarea. Respeta deshabilitacion de Windows y revierte ante fallo de registro o preferencias.
- Captura local de Windows antes de apariencia/backdrop. El inicio de segundo plano no activa la ventana; una peticion temprana de mostrarla ya no queda anulada por Loaded/Hide.
- Recibos keyboard-local-ready y keyboard-protected-ready por sesion. No registran consultas ni texto escrito.
- ShowScout reutiliza el catalogo; watchers y revision periodica detectan altas/bajas. Invalida solo los metadatos/iconos afectados y comprueba tambien destino/icono resueltos. Actualizacion manual permite renovar todo.
- Recuperacion: cuando falta marcador previo o cambia el dominio USN, invalidar es obligatorio. Evita abrir esos archivos solo para decidir lo ya establecido. Conserva controles de acceso/identidad para reutilizar contenido y todos los fences/checkpoints.
- Apertura de herramientas externas desde carpeta personal para no bloquear la instalacion como CWD.
- Scout.exe --exit solicita al propietario del mismo perfil el cierre normal y drenado. Si no hay instancia, no inicia una nueva.
- Version del teclado propagada desde el constructor de paquetes; distribucion sin PDB.

Se integran ademas las reparaciones locales 0.13.7–0.13.11: almacenamiento progresivo/cache, error de busqueda/afinidad, historial e iconos genericos, grupos de inicio, diagnostico fuera de WPF, reacciones de mascota y aro, recuperacion grafica AMD y foco mediante atajo registrado. Ver documentos individuales para evidencia y limites.

Validacion: 117 contratos de registro de inicio; 120 comprobaciones de mantenimiento; 74 WPF (incluye foco real en fixture, busqueda, recuperacion grafica y cierre drenado); 3 escenarios de cache concurrente. Compilacion WPF Release sin advertencias. Las pruebas usan perfiles aislados. No equivalen a aceptacion del primer acceso tras reinicio completo del equipo. El destello reportado requiere una nueva comprobacion fisica tras instalar.

Memoria: no se cambia modelo, dimensiones ni politica de retiro solo para reducir una cifra. El worker ya libera la sesion en reposo; el pico observado no acredita fuga. No hay una nueva medicion comparable de latencia/RAM en corpus personal, por lo que no se promete un porcentaje de mejora.

Distribucion: fuentes en repositorio privado; instalador y oferta Preview en Scout-releases. Stable no recibe una version alpha. Feed RSA-PSS con clave CNG existente; no equivale a Authenticode. Sin certificado Authenticode disponible, la preliminar informa la advertencia de Windows. La actualizacion mantiene Avisar/Manual, sin ejecucion silenciosa.

La descarga diferencial y el adaptador automatico del instalador no se implementan en esta version: requieren un contrato de paquete base y recuperacion probado; el canal ofrece un paquete completo con el instalador transaccional existente. No se reetiquetan como terminadas las brechas del plan CORE01.

Git: main remoto conserva historia importada separada. La continuidad actual contiene la evolucion del producto; los unicos dos nombres antiguos ausentes son SemanticDocumentProcessor.cs y SemanticResourceSession.cs, reemplazados en la evolucion del backend. Se unen las historias conservando el arbol actual y todos los commits anteriores, sin force push.

## Instalacion y publicacion completadas

Instalada 0.13.12 en el destino vigente mediante transaccion, identidad eb3994849aff4e73a2c7b23e3426ad4a. Verificados 2191 archivos y 27 archivos persistentes del perfil sin cambios, accesos conservados. Run eliminado exclusivamente tras verificar la tarea Scout Open at Login para el mismo usuario/destino, sin elevacion de interfaz. Componente protegido de teclado 0.13.12: 400 hashes verificados; preparacion integrada retorno 0.

El primer intento revirtio por una instancia sin ventana de Recortes heredada de Scout anterior, con handle CWD al destino. Se verificaron PID/parent muerto/comando ms-screenclip:/ausencia de ventana y el handle antes de liberar solo esa instancia. La otra instancia de Recortes se preservo. El reintento completo confirmo perfil y archivos.

En nuevo arranque de Scout, teclado local listo 0.8 s despues del recibo started y protegido 1.8 s despues. Son etapas de esta sesion, no una medicion de reinicio ni comparacion de rendimiento. Usuario confirmo primera pulsacion delante de otras ventanas y Win+E sin bandeja; recibo nativo Tap1=16 ms, Foreground=true, ForegroundGrant=true, cero fallos. Reinicio completo del equipo sigue pendiente.

Validacion adicional: 144 pruebas transaccionales del instalador, total 597 comprobaciones, y prueba real aislada de inicio en segundo plano/cierre --exit. Verificacion offline del feed con la clave publica fijada y por HTTPS en el canal real. App y componente compilados desde f262661e90b9f3946242c8a1a5a919440dbf1290; cambios posteriores solo herramientas de publicacion/avisos/documentacion, sin diferencias en src.

Release publica: https://github.com/Alexis12240/Scout-releases/releases/tag/v0.13.12-alpha.20261116
ZIP completo 1414585142 bytes; SHA-256 2a8f014bb5f2c73ba0d570f95197b6f0242c1427980d35a9d1887ead8afc993f. Manifiesto SHA-256 55cc10e84dcdae62ee8ad271aba6f785354b5635c0a1614207f76e9d28626a0e. Coinciden con los digests calculados por GitHub. CRC del ZIP completo verificado antes de publicar. Feed Preview RSA-PSS autentica esos hashes; Stable queda intacto.

Evidencia local excluida de Git: .evaluation/release-01312 y consolidacion-2026-10-28/reparacion-2026-11-16c. No subir perfiles/logs/capturas personales al repositorio publico.

Verificacion final de distribucion: descarga publica anonima completa de 1414585142 bytes en 227.42 s; SHA-256 coincide con el ZIP local y el descriptor firmado. Repositorio de fuentes confirmado privado, distribucion confirmada publica; release preliminar publicada (no draft), tres activos: ZIP, manifiesto y SHA256SUMS. Arbol de trabajo limpio tras commits/push; main privado contiene la continuidad actual.
