# Guardado durante tareas y carpetas — 0.12.4

La captura del usuario confirma que 0.12.2 aún rechazaba OCR/audio durante tareas
activas. También omitía carpetas: el ZIP ZoomIt aparecía y su carpeta extraída no.
No se considera que las comprobaciones anteriores hubieran cubierto estos casos.

## Cambios

- Preferencias guardan OCR, audio, dispositivo, alcance y procesamiento mientras
  hay tareas activas. La tarea conserva su configuración capturada; las siguientes
  usan la nueva. El aviso distingue guardado de aplicación a futuras tareas.
- FP32 permanece deshabilitado con explicación cuando el motor seleccionado es
  llama.cpp. No se presenta un ajuste incompatible como editable.
- Carpetas tienen catálogo/FTS propio, autorización y exclusiones. No entran en
  extracción ni embeddings. Aparecen como Carpeta junto al ZIP; creación, renombre
  y eliminación publican nombres antes de terminar la reconciliación descendiente.
- Una migración aditiva marca cobertura de carpetas pendiente una sola vez; la
  reconciliación normal la completa conservando el catálogo y el texto existentes.
- La vista se refresca al cambiar el catálogo aunque ya muestre semántica. Reutiliza
  evidencia semántica guardada y valida su acceso; no vuelve a inferir el modelo.
  Una consulta anterior no puede sobrescribir el texto nuevo del usuario.
- Los prefijos de herramientas, como `device man`, evitan inferencia innecesaria
  mientras se escribe. Documentos siguen siendo buscables; ejecutar exige selección.
- Extracción, hash y PDF usan un buzón derivado independiente del descubrimiento.
  Conservan presupuestos, cancelación y drenaje físico al cambiar el alcance.
- El journal reserva capacidad reciente por raíz y recorre el atraso mediante
  cursor durable. No confirma ni elimina eventos al seleccionarlos; mantiene gaps,
  cambios de contenido y confirmación exacta por generación. Un evento antiguo
  no confirmable ya no monopoliza cada lote de 512.
- El arranque encola la primera reconciliación de nombres antes de activar el
  mantenimiento de parsers y la indexación semántica automática.

## Comprobaciones

Carpetas 24, Index 37, Hybrid 86, NativePriority catálogo 54, Preferences 35,
Actions 103 y una ejecución WPF combinada de 66 comprobaciones aprobaron.
Fixture combinado: `.evaluation/startup-0f273c81e325461d9e3638bc810ac247`.
Prueba guardado real durante cinco estados ocupados, reapertura y extracción
retenida; prueba carpeta junto al ZIP, renombre, eliminación, conservación de
semántica y rechazo de publicación de una consulta obsoleta.
App Windows x64 publicada sin advertencias ni errores.
Son fixtures controlados; no acreditan latencia universal ni estabilidad prolongada.

Catalog: 64 comprobaciones (14 nuevas) con parser/scan físicamente bloqueados y
cola de 2001 eventos. Cambios recientes de Downloads entran pese al ruido de Work;
el cursor visita todos los eventos retenidos y sobrevive reapertura. Los planes
SQLite de selección usan índices de generación/raíz sin ordenar toda la cola.

## Funciones sobre las que preguntó Alexis

`Liberar modelo de memoria` retira la sesión/proceso nativo de RAM/VRAM cuando no
hay tarea o consulta activa. No borra el GGUF ni los índices; el siguiente uso
puede volver a cargarlo. Se revisaron `TrayMenu`, `ScoutCommands` y `ReleaseWorker`.

El desinstalador está registrado en Aplicaciones instaladas de Windows desde
0.12.2 y conserva perfil/modelos y servicio NTFS externo. Su comando registrado
apunta al `uninstall/Scout.Setup.exe` de la instalación actual. No se ejecutó una
desinstalación destructiva para responder la pregunta.

No hay detector/actualizador automático de nuevas versiones. El acuerdo vigente
mantiene esa función conceptual; las actualizaciones actuales son manuales.
La reparación no implica que todas las capacidades de Scout estén aceptadas.

## Aplicación local

Evidencia: `consolidacion-2026-10-28/reparacion-2026-11-12b`.
Preparación reutiliza por enlaces duros los binarios/runtime intactos y guarda
sólo los archivos distintos; no duplica modelos ni hace otro respaldo del perfil.
El motor de instalación conserva sus verificaciones y reversión transaccional.
Se requiere cierre normal de Scout antes de aplicar. El resultado `installed.json`
se emite únicamente tras verificar instalación y preservación del perfil.

Primera aplicación 0.12.3 verificada: identidad `55deabf209f24a69872391db5620a0b9`, 1796 archivos
de producto, 22 archivos superiores del perfil idénticos antes/después de la
transacción, inicio y accesos conservados, `CleanupDeferred=false`.
Cambian seis binarios/metadatos (5.906.217 bytes); respaldo pequeño de binarios
anteriores conservado junto al respaldo completo ya existente de la reparación
anterior. No se generó otro respaldo de bases/modelos.

La validación habitual posterior detectó 208852 eventos pendientes, incluido ZoomIt,
y cero carpetas publicadas: el parser y los eventos antiguos impedían el avance
inicial. Por eso la prueba pequeña de carpetas no se presentó como aceptación
real. La 0.12.4 añade las correcciones de cola y orden de arranque descritas arriba.
La limpieza de `published` y `payload` de `.evaluation/repair-0123` fue bloqueada
por la revisión automática; estos temporales no se borraron ni se intentó otra vía.

La segunda aplicación usa la misma preparación, con 5.915.869 bytes distintos,
y evidencia en `reparacion-2026-11-12c`. El instalador terminó su commit; la primera
comparación del perfil detectó `changes.sqlite-shm`, modificado durante una
consulta SQLite de sólo lectura realizada por esta tarea en paralelo a la
verificación. Se verificó después cada binario y cada archivo del perfil: los
otros 31, incluidas bases, WAL y preferencias, conservaron sus hashes. Sólo ese
archivo de memoria compartida difirió. No se repitió la instalación ni se restauró
ninguna base. `installed.json` registra esta distinción y la versión registrada.

La 0.12.4 arrancó y responde. El catálogo habitual publicó ZoomIt y otras carpetas
sin borrar la cola antigua. El probe usa el mismo `Scout.Core.dll` que la instalación
(SHA-256 `5920B6C5F5688D37CE8C1682FE29CC639B17A631985909BC2F0F79535A898964`).
`live-zoomit-after.json` registra la búsqueda por nombre en el perfil habitual;
no es una captura visual ni certifica toda la búsqueda semántica.
