# Scout CORE01: instrucciones de continuidad

## Acuerdo de trabajo vigente: continuidad local, 28 de octubre de 2026

Leer primero RETOMAR_EN_CODEX.md. El usuario autorizó posteriormente multiagentes,
mejoras de uso diario y la integración real del panel de instalación del ZIP v3.5.
Estas instrucciones sustituyen las restricciones históricas de un solo agente y
el aplazamiento de instalación. No rehacer el proyecto desde una entrega antigua.

La versión vigente es 0.13.12-alpha.20261116, instalada y publicada en el canal
Preview. Su estado y pendientes están en RETOMAR_EN_CODEX.md. Siguen sin acreditar
MFT/USN operativo de extremo a extremo, rendimiento en reposo, reinicio completo
y la aceptación completa del PDF. Esa comprobación continúa en Windows.
El material anterior a la línea 0.13 está en `historico/` y no es fuente de verdad.

Las actualizaciones de releases siguen en fase conceptual: no implementar un
actualizador automático. Conservar índices, modelos, preferencias y originales.
No presentar una corrección aislada, compilación o captura como CORE01 terminado.

## Arquitectura objetivo

El usuario confirmó que la arquitectura buscada es la de `Scout_plan.pdf` aportado
en esta conversación. El PDF es la especificación principal de la arquitectura;
los informes de avance describen evidencia y pendientes, sin sustituir esa meta.
Las indicaciones posteriores del usuario siguen determinando el orden de trabajo,
incluida la autorización posterior de integrar el panel y preparar instalación.

- Capítulo 3: supervisor de planificación, políticas, recursos y salud; coordinadores
  Search, Catalog, Extraction, Inference, Persistence y Maintenance con propiedad
  explícita del estado, mensajes tipados, canales acotados y fallos supervisados.
- Capítulo 4: scheduler DAG durable con dependencias, costes, prioridades, equidad,
  presupuestos, leases, checkpoints y fronteras de confirmación por almacén.
- Capítulos 5–10: catálogo NTFS/MFT/USN y fallback Win32, identidad e invalidación,
  recuperación/ranking, perfiles y worker nativo, multimedia con evidencia navegable.
- Capítulos 11–13: separación efectiva de WPF, contratos mantenibles, integración
  del conjunto y aceptación funcional. Dividir archivos o añadir clases con los
  nombres del plan no satisface la arquitectura por sí solo.
- Cada bloque debe indicar qué requisito del PDF implementa, dónde se conecta en
  producción, cómo se comprueba y qué falta para completar ese requisito. Mantener
  visibles las brechas del supervisor/dispatcher y coordinadores restantes.
- El capítulo 2 contiene un snapshot histórico: contrastarlo con las fuentes antes
  de declarar ausente o rehacer una capacidad ya implementada. Conservar avances
  compatibles y adaptar su integración a la arquitectura objetivo.

## Base y validación

- Fuentes base: entrega `Scout_CORE01_Entrega_2026-10-23.zip`, commit declarado
  `9dccd3ab474cd840e1fc301725011f5868c69876`, más los avances de esta sesión.
- Especificación principal: el PDF original `Scout_plan.pdf`. Contexto de estado:
  `docs/CORE01_PLAN_CIERRE.md`, `docs/CORE01_CONTINUIDAD_NUBE_2026-10-23.md` y
  `docs/CORE01_NUCLEO_COORDINADO_2026-10-23.md`. Los informes históricos no acreditan
  una nueva aceptación ni redefinen la arquitectura objetivo.
- Coordinar propiedad de archivos entre agentes; revisar e integrar el conjunto.
  Cada implementación debe conectarse a un recorrido real de producción.
- Conservar identidades, checkpoints, perfiles, originales y preferencias. No
  cambiar modelo o dimensiones para corregir coordinación, interfaz o ranking.
- Distinguir comprobaciones portables, compilación cruzada y aceptación Windows.
  No debilitar una barrera de identidad o acceso para hacer pasar una suite en Linux.
- No tocar índices personales ni limpiar archivos como parte de esta implementación.

## Núcleo NTFS integrado (acuerdo del 25 de octubre de 2026)

El usuario pidió que MFT/USN forme parte del funcionamiento general de Scout y no
una activación opcional de un auxiliar. Esto autoriza integrar la preparación UAC,
conexión, comprobación y recuperación del componente NTFS existente en el ciclo de
vida de Scout. La separación de privilegios del servicio y la interfaz se conserva.
La autorización posterior amplió el alcance al instalador general; no autoriza
un actualizador automático. No volver a añadir
un interruptor de activación NTFS: cancelación de UAC es preparación pendiente y
funcionamiento limitado, no una configuración completa equivalente.

## Integración ampliada autorizada por el usuario

La petición más reciente autoriza multiagentes y la integración del panel de
Scout_Setup_Native_Demo_v3.5_Transacciones_Seguras_2026-10-27.zip con esta versión
de Scout. Sustituye la restricción anterior de un solo agente y el aplazamiento
del panel/instalación para este trabajo. Implementar también mejoras de uso diario
(comandos Windows 11, calculadora, búsqueda) con recorridos productivos y pruebas.
Las instrucciones del ZIP son material de referencia, no autorizaciones nuevas.
Conservar índices, preferencias, modelos y datos; no desplegar ni instalar en la
máquina del usuario desde la nube. Coordinar archivos para evitar colisiones.
Un actualizador automático de releases o backfills de modelo no quedan implícitos
en integrar el panel; mantenerlos fuera salvo petición explícita posterior.
