# Scout 0.13.5 — usabilidad y medición local

## Cambios

- Resultados documentales ampliables en lotes de 100 mediante Mostrar más resultados. Se conserva la lista durante la ampliación; cambiar consulta, modo o raíz vuelve al primer lote. El límite solicitado atraviesa nombres, texto/PDF/transcripciones, fusión semántica, multimedia y actualización guardada. El aprendizaje reordena sólo la cabecera de 100, conservando el resto.
- Catálogo de 34 destinos concretos de preferencias ES/EN. Idioma, tema, transparencia y otros controles abren su sección con el control filtrado. Las solicitudes explícitas de Windows conservan ese destino; buscar actualizaciones conserva su acción directa.
- El desglose general de almacenamiento usa AllocationSize de metadatos NTFS, deduplica identidades y no atribuye el tamaño lógico remoto de los placeholders. OPEN_NO_RECALL y OPEN_REPARSE_POINT evitan pedir datos para medirlos. Directorios con recuperación pendiente se omiten. Tamaños desconocidos y entradas remotas se declaran; la cobertura sigue limitada por tiempo y número de entradas. El detalle propio de Scout conserva su medición lógica y Papelera conserva la cifra informada por Windows. Programas instalados son inventario declarado por sus desinstaladores; no se suman sus estimaciones al escaneo. No se borró ni descargó contenido personal.
- Se conserva la identidad de iconos y bandas; se retira el marco exterior de la vista de almacenamiento.
- Mascota vectorial: atención, exploración en ambos ejes, primer hallazgo, actualización posterior, vacío, error y cancelación. Deformación y giro sutiles de la forma oficial; se conserva el parpadeo. La referencia HTML del usuario se trató como referencia visual. Temporizador de movimiento sólo durante actividad/transición, detenido al ocultar, desactivar animaciones o activar alto contraste. No se activa micrófono ni se implementa panel de procesos.

## Windows sola: corrección candidata, pendiente de aceptación física

El intento anterior no impidió Inicio en el equipo del usuario. La nueva máscara usa VK_FF key-up seguido de Win-up extendida en un único SendInput, conservando Win-down y los atajos combinados. Si Windows rechaza la inyección se mantiene la salida segura anterior y se registra el fallo. No se afirma que esto resuelva el caso físico hasta probarlo en la instalación.

Cada activación física de Windows sola sobrescribe `shortcut-last-tap.json` en el perfil, 300 ms después: estado visible/activo, contadores del hook, error de máscara y nombre de proceso en primer plano. No registra texto, consultas, teclas escritas, títulos de ventanas ni rutas de documentos. CUA no pudo enumerar la ventana flotante instalada aunque el usuario la abrió; una pulsación simulada tampoco es prueba del camino físico, pues el hook ignora eventos inyectados.

## Evidencia antes de instalar

Logs: `.evaluation/repair-0135/`.

- `actions.log`: 122 contratos de acciones; no ejecutan herramientas del sistema.
- `coordinator.log`: 81 contratos; incluye 100/200/245 en fusión semántica y actualización de sesión completada, cancelación y rechazo de publicaciones obsoletas. Fuentes sintéticas, sin inferencia real del modelo.
- `data.log`: 30 comprobaciones PDF/almacenamiento/canal. Archivo disperso real: 64 MiB lógicos, 65,536 bytes asignados. Clasificación con esa asignación y placeholder simulado excluido. No constituye ensayo de todos los proveedores de nube. Fixture de symlink declara SKIP por falta de privilegio.
- `daily.log`: 34 comprobaciones WPF en perfil aislado; 245 archivos reales por nombre y contenido, páginas 100/200/245, reinicio de paginación, apertura real del control de idioma, estados/generaciones de mascota y cierre asíncrono. Incluye montaje renderizado `mascot-reactions.png` en la carpeta fixture indicada al final del log.
- `hooks.log`: instalación/disposición del hook real en hilo dedicado y contratos de Windows sola/Win+E sin generar entradas. No sustituye la pulsación física ni demuestra que Inicio queda oculto.

Publicación win-x64 y paquete completo se verifican por hash antes de solicitar cierre. El reemplazo usa instalador transaccional y conserva perfil, inicio y accesos, con respaldo pequeño de binarios. No se publica el repositorio privado ni un instalador público en esta reparación.

## Referencias técnicas

- [Máscara del menú en PowerToys](https://github.com/microsoft/PowerToys/blob/main/src/common/interop/HotkeyManager.cpp).
- [CreateFile: OPEN_NO_RECALL y OPEN_REPARSE_POINT](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew).
- [Atributos de archivos y recuperación](https://learn.microsoft.com/en-us/windows/win32/fileio/file-attribute-constants).
- [Tamaño de un archivo disperso](https://learn.microsoft.com/en-us/windows/win32/fileio/obtaining-the-size-of-a-sparse-file).

## Instalación verificada

Aplicada tras cierre normal confirmado por el usuario. `installed.json` confirma
1796 archivos por hash, 21 archivos persistentes de perfil idénticos, inicio y
accesos conservados, identidad `7d00f50db3ef42ffa663bfd3260b68fe`. Respaldo pequeño
en `consolidacion-2026-10-28/reparacion-2026-11-15c/binarios-anteriores`.
`startup-0135-probe.json` confirma tarea Running sin Delay, prioridad 5, proceso
principal `--background` y recibos started/window-loaded/local-index-ready de
0.13.5 sin fallos. El build conserva el sufijo informativo del commit previo de
compilación incremental; la identidad reproducible de esta instalación es el
manifiesto SHA-256 `8963C782B61BCE131DE1C8ADD76309FC4A1AE206C5DE7340730965629B3535DD`.
Aceptación física de Windows sola solicitada; no confirmada todavía.
