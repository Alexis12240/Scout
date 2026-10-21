# Política determinista del dispositivo semántico

`Scout.Core.SemanticDevicePolicy` es un modelo puro: no detecta hardware, consulta batería, crea procesos, mide GPU ni modifica índices. El host inyecta capacidades verificadas, alimentación, perfil requerido, hora y disponibilidad de un límite seguro entre lotes/consultas.

## Compatibilidad y selección

- `SemanticDeviceCapability` identifica una combinación exacta de dispositivo, backend y perfil. Detectar una GPU no permite marcar `Validated=true`: el host debe haber comprobado ese backend y perfil. El identificador de dispositivo debe ser estable para el backend; no debe derivarse de la posición accidental de una lista.
- `RequiredProfileId` es obligatorio y se compara exactamente. Un modelo Q8 no se considera compatible con un índice FP32 por compartir dimensión. Si no hay backend validado compatible, la política devuelve `Available=false`, `Backend=Unavailable` y un motivo explícito.
- Una integrada solo es elegible con `LlamaCppVulkan` validado y perfil compatible. PyTorch CUDA en un adaptador integrado se rechaza como combinación contradictoria.
- Auto con alimentación de red: NVIDIA compatible, después CPU compatible. La integrada no se elige automáticamente por el mero tipo de adaptador.
- Auto en batería: CPU compatible. `Auto con integrada` es una opción expresa que sí prefiere integrada Vulkan compatible antes de CPU (y admite esa alternativa también en red cuando no hay NVIDIA). No se afirma que usar una integrada ahorre energía: requiere medición real frente a CPU. No se activa NVIDIA cuando existe CPU válida; en el modelo puro NVIDIA solo es último recurso si no hay otra combinación compatible validada y el motivo lo declara.
- Preferencias NVIDIA/Integrada explícitas mantienen esa elección aun en batería, si está validada. Cuando falta soporte, se ofrece CPU compatible como alternativa explícita; nunca se etiqueta CPU como si fuera la GPU solicitada. CPU no recurre a GPU automáticamente.
- Se preservan las preferencias legadas `Auto`, `CPU` y `CUDA` (alias de NVIDIA). Una preferencia desconocida cae a CPU compatible con un motivo que explica el problema.
- A igualdad de adaptador se prefiere el backend PyTorch vigente sobre Vulkan y, en CPU, PyTorch sobre llama.cpp. No es una clasificación de velocidad: evita cambiar de backend sin necesidad. La aceleración medida puede fundamentar otra política futura, preservando perfiles.

## Transiciones sin interrumpir trabajo

`Select(request, capabilities)` explica la recomendación sin ejecutar nada. `Evaluate(state, request, capabilities, now, safeBoundary)` añade estado puro de transición.

El host debe conservar `transition.State`; `State.Applied` identifica la selección aplicada y `Recommended` la recomendación nueva. Mientras `PendingSafeSwitch=true`, no debe presentar la recomendación como motor activo. Solo `SwitchNow=true` autoriza al host a cerrar/crear motores, siempre en un límite seguro declarado por el host. Si la selección aplicada pasa a no disponible, el host detiene la siguiente solicitud en lugar de usar un backend incompatible.

Cuando `SwitchNow=true`, ese `State` representa el resultado propuesto de una aplicación exitosa: el host confirma `Applied` únicamente después de crear/configurar correctamente el motor. Si esa operación falla, conserva el estado anterior, invalida la capacidad fallida y vuelve a evaluar. Una decisión de política no constituye una prueba de inicialización real.

Los cambios automáticos requieren una recomendación estable durante 10 segundos y 30 segundos desde el último cambio. Una oscilación que devuelve la recomendación al motor actual borra el candidato pendiente. La primera selección, recuperación desde no disponible, cambio explícito de preferencia y pérdida de capacidad del motor activo omiten estos retardos, pero siguen esperando el límite seguro. No se cambia la selección a mitad de un lote o consulta.

Los tiempos son inyectados; el host debe usar una referencia temporal consistente. La política no programa temporizadores. Un cambio de alimentación necesita observaciones posteriores para completar la transición.

## Verificación

`dotnet run --project tests/Scout.Device.Checks -c Release` ejecuta casos sintéticos sin hardware ni datos reales: preferencias legadas, selección AC/batería, integrada no validada, perfiles incompatibles, combinaciones contradictorias, selección independiente del orden, cambios diferidos, anti oscilación, intención manual y pérdida de capacidades. Estos resultados no prueban soporte Vulkan real ni rendimiento de ninguna GPU.
