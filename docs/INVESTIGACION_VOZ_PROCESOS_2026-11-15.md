# Investigación: dictado y procesos dentro de Scout

15 de noviembre de 2026. Investigación solicitada por el usuario antes de
implementar estas funciones. No se activó el micrófono, descargó un modelo ni
terminó ningún proceso. Propuesta pendiente de decisión; no es aceptación CORE01.

## Base comprobada en Scout

La aplicación es WPF/.NET, con instalación por usuario, no MSIX. La edición
normal excluye SemanticWorker/PyTorch y el script embedding_worker.py. El motor
activo es nativo; puede usar un proceso Scout.exe --native-embedding-worker.
Esto aísla cómputo y fallos del proceso de interfaz, con tuberías y límites.

Ya existen SpeechTools, MediaLocalAsr y WhisperWindowSession para transcribir
archivos locales con whisper.cpp: manifiesto con huellas, idioma, cancelación,
límites y procesos sin shell. No equivalen a dictado. La sesión actual arranca
un CLI y escribe audio temporal por ventana: sería costoso e inapropiado hacerlo
por cada resultado parcial del micrófono. Existe dependencia NAudio.Wasapi;
no se encontró un flujo implementado de captura para dictar búsquedas.

Native.AppWindows y RequestClose ya enumeran ventanas y piden cierre normal.
Las métricas del motor supervisado son de los hijos propios, no un administrador
de procesos del sistema. Falta un muestreador de procesos y una vista virtualizada.

## Alternativas de voz

| Alternativa | Evidencia y limitación | Decisión propuesta |
| --- | --- | --- |
| Windows.Media.SpeechRecognition | Microsoft exige identidad de paquete; las restricciones de dictado requieren reconocimiento en línea. No encaja directamente con la distribución actual. | No usar como base local de esta entrega. |
| Windows AI Speech | Microsoft lo documenta como experimental y no apto para producción. Impone requisitos de empaquetado. | Vigilar evolución; no convertirlo en dependencia obligatoria. |
| whisper.cpp | Implementación C/C++, Windows y modelos multilingües. Ya existe integración parcial en Scout. El ejemplo de streaming se presenta como prueba de concepto. | Primera candidata para una prueba aislada; todavía no una promesa de latencia. |
| Whisper propio sobre Windows ML | Microsoft documenta una canalización de encoder/decoder/tokenizer con cancelación. Agrega distribución y validación de modelos y proveedores. | Alternativa a comparar si mejora consumo/latencia en el hardware objetivo. |

Fuentes primarias consultadas:
[Windows SpeechRecognition](https://learn.microsoft.com/en-us/windows/apps/develop/input/speech-recognition),
[Windows AI Speech](https://learn.microsoft.com/en-us/windows/ai/apis/speech-recognition),
[whisper.cpp](https://github.com/ggml-org/whisper.cpp),
[ejemplo stream](https://github.com/ggml-org/whisper.cpp/tree/master/examples/stream),
[Windows ML con Whisper](https://learn.microsoft.com/en-us/windows/ai/new-windows-ml/runtime/speech-recognition).
Las condiciones de las APIs pueden cambiar; verificar otra vez antes de fijar versiones.

### Diseño recomendado para una primera prueba

Activación explícita mediante botón o atajo; indicador visible de escucha,
selección de idioma español/inglés y micrófono. Nada de escucha permanente ni
palabra de activación inicialmente. Texto parcial distinguible del confirmado;
al finalizar se coloca una consulta editable. Dictar nunca ejecuta una acción.
Escape, cerrar/ocultar Scout, cambio de dispositivo o revocación de acceso
cancelan y liberan captura. No guardar audio ni transcripciones en registros.

Captura PCM con cola acotada y detector de actividad; trabajador nativo dedicado
que mantenga el modelo durante la sesión y envíe resultados con identidad y
revisión. Descartar respuestas tardías. Compartir el presupuesto de inferencia
con búsquedas/indexación, priorizando la interacción. No ejecutar simultáneamente
dos trabajos pesados sin presupuesto. La interfaz sólo publica resultados;
captura, resampleo e inferencia quedan fuera de WPF. Reutilizar validación de
artefactos y supervisión existentes, adaptando el contrato de sesión.

Comparar modelos multilingües tiny/base/small, sin elegir por su nombre. Medir
inicio frío/caliente, primer parcial y final p50/p95, errores en nombres propios,
archivos y herramientas, CPU/RAM/energía en batería, ruido, acentos y silencio.
Prueba mínima: frases españolas/inglesas, cancelación, micrófono ausente/ocupado,
permisos revocados, desconexión y resultados tardíos. Latencia y consumo actuales:
SIN MEDICIÓN. No instalar un modelo adicional hasta revisar tamaño y resultado.

## Panel de procesos

Primera fase propuesta: búsqueda por nombre, PID, CPU y memoria, agrupación por
aplicación con expansión, ordenación estable y acceso al Administrador de tareas
de Windows. Mantener la lista visible al actualizar para no perder selección.
Sin pretender reproducir GPU, red, servicios o inicio de Windows desde el día uno.

Muestrear fuera de WPF, como máximo aproximadamente una vez por segundo mientras
la página esté visible; detener al ocultar. Lista virtualizada y una sola lectura
en curso. CPU = diferencia de TotalProcessorTime / tiempo monotónico transcurrido
/ procesadores lógicos * 100, etiquetando esta escala. El primer dato queda sin
medición. WorkingSet64 no es memoria exclusiva: no sumar árboles como si no
compartieran páginas. Acceso denegado/proceso terminado se muestra como no
disponible; no elevar Scout para enumerar todo. Desechar handles tras muestrear.
[API Process](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process?view=net-10.0),
[WorkingSet64](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.workingset64?view=net-10.0).

Para acciones futuras: identidad PID + hora de creación, revalidada al actuar
para evitar operar sobre un PID reutilizado. Separar solicitar cierre normal
de terminar a la fuerza. La primera puede mostrar el diálogo de guardar de la
aplicación; la segunda requiere confirmación concreta, nunca ejecutarse por texto
dictado. No ofrecer finalizar procesos críticos/propios desde esta primera fase.
No convertir fallos de acceso en permisos inventados ni prometer que se cerró
un proceso sin observar su salida.
[CloseMainWindow y Kill](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill?view=net-10.0).

Validar con procesos de prueba propios: nacimiento/salida durante muestreo,
reutilización simulada de PID, acceso denegado, UI cerrada con lectura pendiente,
selección estable y escalado CPU. Los cierres reales sólo sobre esos fixtures.
Después medir impacto mientras Scout indexa, busca y funciona en batería.

## Orden de implementación propuesto

1. Corregir almacenamiento/comandos/tecla Windows y validar uso diario.
2. Prueba aislada de captura + dictado local, con métricas anteriores.
3. Panel de procesos de sólo consulta y medición de su coste.
4. Decidir con evidencia modelo, distribución y acciones de cierre; integrar
   contratos de supervisor y presupuestos antes de ampliar funciones.

La tendencia a asistente general es una dirección de producto, no prueba de
que el supervisor del plan de Scout ya esté completo. Mantener servicios
separados, interfaces tipadas y permisos por acción; no introducir un ciclo de
escucha o muestreo global dentro del buscador WPF.
