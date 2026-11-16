# Windows sola: fallo reproducido y candidata 0.13.9

El usuario confirmó que ninguna de diez pulsaciones mostró Scout. La secuencia
capturada del auxiliar registró veinte entregas (contadores 41–60), 0–16 ms,
sin pendientes. WPF alternaba Visible/Active, pero el primer plano permanecía en
ChatGPT o Explorer. La prueba física de 0.13.8 ha fallado.

0.13.9 usa GetForegroundWindow e IsWindowVisible para decidir mostrar/ocultar.
Solicita activación antes de monitor, apariencia y catálogo; verifica el resultado
nativo y permite dos reintentos acotados, cancelados al ocultar/cerrar. El auxiliar
solicita AllowSetForegroundWindow directamente en la entrega del evento físico,
sin otra cola intermedia; conserva la identidad del proceso validado. El registro
local distingue permiso concedido, retorno de activación y primer plano real.

Verificación: compilación/publish de app y auxiliar sin errores; 24 checks WPF
con perfil aislado (seis específicos de foco, ocultación y reintentos); 20 contratos
del auxiliar. Launcher nativo conserva hash. Los checks WPF verifican una ventana
real de Windows, pero no sustituyen la prueba física delante de otra aplicación
o una ventana elevada.

Estado actualizado: app y auxiliar 0.13.9 instalados. App: 1796 archivos y 25
archivos del perfil verificados; inicio y accesos conservados. Auxiliar: 401
archivos por hash, ACL administrativa y cero triggers. Primer RunAs sin autorizar;
segundo RunAs con ventana normal: exit 0. Arranque real con window-loaded y
local-index-ready; protocolo 2 conectado. Windows sola y Win+E: prueba física
PENDIENTE.
Se conservan índice, modelos, perfil e inicio. No acredita CORE01 completo.

Evidencia: .evaluation/investigation-0139/tap-sequence.json,
.evaluation/focus-0139/*checks.log y reparacion-2026-11-15h/delta-prepared.json.
