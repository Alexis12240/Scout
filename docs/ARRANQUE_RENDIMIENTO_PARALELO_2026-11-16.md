# Revision de reinicio, rendimiento y trabajo paralelo - 16 nov 2026

Windows registra arranque a las02:26:57.5(Cancun). La tarea de inicio se ejecuto a
las02:27:20 y apunta a LocalAppData/Programs/Scout/Scout.exe --background, sinDelay.
HKCU Run apunta a la misma ruta. Se observaron estas dos entradas; no se cambio su
configuracion en esta revision. Una unica ruta de inicio es una mejora propuesta,
no una correccion aplicada. La interfaz no pide elevacion en su tarea de inicio.

SesionyPID12072:0.13.11/background, started02:27:31.014,window-loaded02:27:33.622,
local-index-ready02:27:37.520,activated-existing02:28:07.688. Despues aparece una
sesion manualPID21084 desdeExplorer a02:28:21.414 de la misma version. No consta en
este ledger por que termino la instancia anterior. No hay evento de caida Scout
observado en el intervalo consultado, lo cual no demuestra por si solo cierre normal.
La version instalada committed sigue cd49679ec2c149d5ab321d0a8eb633b1/0.13.11.

El usuario reporta Inicio deWindows un instante y luegoScout. Por tanto la version
tras reinicio esta confirmada, pero falta eliminar ese destello; no llamar impecable
el primer acceso despues del arranque completo. Hipotesis a medir: etapa de registro
del atajo/traspaso al componente protegido durante arranque. Agregar tiempos de
proceso-creado/keyboard-ready/first-tap por sesion antes de decidir la correccion.

Rendimiento: muestra10.26s, main21084 consumio10.375sCPU; worker7624,0.015625sCPU.
Main284-294MiBresidentes/130-140MiBprivados; worker269.5MiBresidentes/1241.7MiB
privados. Son muestras de esta carga, no limites ni garantia. La pila main capturada
muestra ContentAccessPolicy.CheckEntry -> IndexStore.CanAccessPath ->
PrepareGapRecoveryAsync. El hilo WPF estaba en GetMessage. Esto identifica trabajo
de recuperacion de rutas, no prueba que toda la CPU venga de esa unica funcion.

Prioridades propuestas, SIN implementar en esta revision:
1. Arranque: instrumentar captura local/protegida, priorizar teclado/primera vista
   sobre comprobaciones pesadas y revisar doble registro Task/Run.
2. Catologo/iconos: ShowScout llama RefreshApps(true); RefreshApps vuelve a catalogar
   y limpia ShortcutMetadata/FileIcons aun sin cambios. Usar watcher y actualizacion
   selectiva manteniendo reparacion generica de iconos/atajos movidos.
3. Recuperacion incremental: revisar por que PrepareGapRecoveryAsync debe comprobar
   rutas tras reinicio, reusar checkpoints validos, limitar lotes y ceder a busqueda.
   Conservar validacion de identidad/permisos y recuperacion real ante huecosUSN.
4. Semantica: ajustar lotes/presupuestos con medicion de latencia yRAM. Ya existe
   liberacion por inactividad:60s sinindexacion/consultaactiva,30s pausado. Evitar
   descargas frecuentes que provoquen recargar el modelo en cada consulta. No
   prometer menos de1GiB con modelo/proyector ni cambiar dimensiones sin aprobacion.
5. Mantenimiento: herramientas externas con directorio de trabajo adecuado para
   evitar bloqueos comoRecortes; actualizaciones por diferencias con reversion y
   verificacion para no copiar2.4GB cuando cambian unosMB.

Proyecto completo de fuentes:
C:/Work/active/Scout/continuidad-2026-10-28/Scout_Fuentes
Rama actual:fix/2026-11-12-incidencias, HEAD6b31c667c801d9f5aecd53fbbaf479fe5b81e2fb.
Los cambios0.13.11 aun estan locales sincommit. Unworktree desdeHEAD no incluiria
esas reparaciones. Antes de separar ramas, fijar una base comun que las conserve.
Leer AGENTS.md y RETOMAR_EN_CODEX.md; especificacion docs/especificacion/Scout_plan.pdf.

Separacion sugerida: interfaz/catalogo/iconos; recuperacion/indexacion; recursos/
semantica; arranque/instalacion. Usar ramas/worktrees y bin/obj separados, perfiles
--data-directory distintos, sin tomar atajoWindows ni cambiar inicio en pruebas.
No ejecutar candidatas sobre LocalAppData/Scout ni instalar desde otros chats en
paralelo. Coordinar MainWindow/App.xaml/Shared y versionado para evitar colisiones.
Esta revision no crea agentes, chats, worktrees ni commits y no modifica instalacion.
