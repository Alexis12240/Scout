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
