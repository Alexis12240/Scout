# Alcance de reparaciones y arranque Windows — 0.12.6

Las correcciones son generales dentro de sus recorridos compartidos; no están
codificadas para ZoomIt, un nombre concreto o una única preferencia.

| Recorrido | Alcance |
|---|---|
| Guardado | Preferencias compatibles y snapshots de tareas activas; conserva límites por motor como FP32. |
| Nombres/carpetas | Raíces seleccionadas con las mismas reglas de acceso/exclusión; ZoomIt fue una comprobación real. |
| Cambios | Eventos por raíz y recorrido del atraso conservando gaps/generaciones. |
| Rendimiento | Fronteras compartidas de SQLite, planificación, caché, sesión y notificación de watchers. |

Esas pruebas no acreditan que todas las capacidades de Scout estén aceptadas ni
que se hayan eliminado todas las posibles pausas o fallos.

## Reinicio reportado

Windows arrancó el 12 de noviembre a las 11:51:55 (Cancún). La tarea de Raycast
se ejecutó a las 11:52:16 con resultado cero. Scout tenía StartWithWindows=true,
entrada Run canónica al ejecutable actual y StartupApproved 02; el proceso
habitual observado nació a las 11:54:37 sin argumentos de inicio, compatible con
la apertura manual reportada. No se encontró crash de Scout en los eventos de
Aplicación 1000/1001/1026 consultados desde ese arranque. No se afirma una causa
de fallo de HKCU Run que esos datos no demuestran.

Alexis pidió «Sólo Scout al iniciar»: se exportó la tarea Raycast y se desactivó
exclusivamente su inicio; la aplicación sigue instalada. Evidencia fuera de Git:
`consolidacion-2026-10-28/inicio-2026-11-12`.

## Integración

- App, Setup y desinstalador comparten registro Run+tarea de sesión por SID/perfil.
- Token interactivo del mismo usuario y LeastPrivilege, sin demora fija, prioridad
  normal, sin condiciones de batería/idle/red y sin límite de ejecución. El
  registro real se hizo sin elevación ni contraseña.
- La preferencia OFF y el desinstalador retiran sólo los registros propios.
  Ejecutables/perfiles/usuarios/argumentos ajenos se conservan. La integración
  revierte al estado anterior si falla una etapa o el guardado.
- Se respeta StartupApproved deshabilitado conocido; no se escriben políticas ni
  se usa la tarea para eludir esa elección de Windows.
- Run queda como compatibilidad. Duplicados con --background salen sin activar
  una ventana; abrir Scout manualmente sigue activando su instancia existente.
- `startup-status-v1.json` conserva sólo los últimos 16 eventos de arranque,
  sesión/proceso/versión/uptime, modo background y clase de error. No guarda
  consultas, contenido ni argumentos arbitrarios. IO serial fuera de WPF;
  reemplazo atómico con reintento acotado sólo para sharing/lock violations.

Windows normalizó el XML al registrar: omitió RunLevel LeastPrivilege y escribió
el nombre de cuenta en el trigger. El validador acepta sólo esa identidad cuando
coincide con el SID del usuario actual, sin traducir cuentas ajenas ni consultar
dominios. Se corrigió también FileNotFoundException de COM al leer tarea ausente.

## Validación

116 contratos de arranque por defecto y comprobación adicional del XML real
normalizado; App/Setup publicados sin advertencias. Una ejecución WPF combinada
pasó 91 comprobaciones de guardado, herramientas, carpetas y recibos, incluyendo
archivo retenido por otro lector y recuperación. Fixture:
`.evaluation/startup-83b32f5a374147ae955a2cc76f5d315a`.

Registro real confirmado: tarea Scout Ready/Limited; Raycast Disabled. El próximo
reinicio real sigue siendo una aceptación separada del registro y prueba a demanda.

## Aplicación y prueba real

0.12.6 instalada, identidad `92d3114c0b044e77a04910c1a8517a19`: 1796 archivos
verificados, 20 archivos persistentes de perfil conservados, inicio y accesos
conservados, `CleanupDeferred=false`. Se reutilizó la preparación existente;
cambian 12 archivos (7.731.646 bytes), incluidos App y desinstalador.
Evidencia de instalación: `consolidacion-2026-10-28/reparacion-2026-11-12e`.

Se ejecutó la tarea real con Start-ScheduledTask, sin elevación ni apertura manual.
Creó PID 24628, `Scout.exe --background`, prioridad Normal. Recibos correlacionados
de 0.12.6: started, window-loaded y local-index-ready, sin clase de fallo. El
resultado de Task Scheduler es 267009 mientras la aplicación permanece en
ejecución, no se interpreta como fallo de arranque.

Un segundo proceso con --background salió con código cero; se conservó un solo
proceso principal y no aparecieron eventos activated-existing. Evidencia:
`inicio-2026-11-12/task-launch-probe.json` y `startup-status-after-task.json`.
La tarea Raycast sigue Disabled. No se reinició Windows para esta comprobación.

## Inicio inmediato solicitado después

Alexis aclaró que busca en cuanto entra a Windows: se retiró la espera artificial
de 10 s de la tarea real, sin detener Scout ni tocar índices/modelos. El scheduler
normaliza PT0S omitiendo Delay; tarea Enabled/Running con la misma acción verificada.
Evidencia `inicio-2026-11-12/startup-no-delay.json` y XML registrado actualizado.
El constructor compartido también usa PT0S. Se publicó e instaló 0.12.7, incluyendo
App/Setup/desinstalador, para que recrear el inicio tampoco restaure los 10 s.
Identidad `1ecbc8ad36ee4de49831dc0e722e40aa`: 1796 archivos verificados, 21 archivos
persistentes del perfil conservados y sin limpieza diferida. Se reutilizó staging;
12 archivos distintos (7.729.702 bytes), sin otro respaldo completo de bases/modelos.
Evidencia `consolidacion-2026-10-28/reparacion-2026-11-12f/installed.json`.

La tarea real, sin Delay, arrancó PID24400 con 0.12.7; recibos started,
window-loaded/local-index-ready. Raycast Disabled. Ver `startup-no-delay-probe.json`
en esa misma carpeta. Los 116 contratos de arranque aprobaron con PT0S. Sigue
pendiente medir el próximo inicio real y el tiempo de carga propio del programa.
