# Motor: primera entrega de la etapa de aceleración

16 de octubre de 2026. Esta entrega incorpora política de alimentación al worker FP32 actual y herramientas aisladas para evaluar el motor nativo. No sustituye el índice ni activa llama.cpp sobre los datos de usuario. Tampoco cambia el modelo, la precisión, la fragmentación o las dimensiones de producción.

## Hardware y prueba real del adaptador

Win32_VideoController identificó AMD Radeon(TM) Graphics y NVIDIA GeForce RTX 3060 Laptop GPU. El binario Vulkan b11671 enumeró AMD como Vulkan0 y NVIDIA como Vulkan1. Los índices Vulkan son identificadores de esa enumeración; una distribución futura debe volver a identificar los adaptadores y no asumir que siempre conservan esos números.

Se ejecutó la CLI real de Scout.Llama.Checks, secuencialmente y con Scout cerrado y sus datos respaldados. Cada prueba cargó el GGUF fijado, envió un documento breve y una consulta, verificó dimensiones/normas/perfil y terminó su proceso supervisado.

| Dispositivo solicitado | Norma documento | Norma consulta | Dimensiones | Proceso terminado |
|---|---:|---:|---:|---|
| AMD Vulkan0 | 1.0000000045 | 0.9999999992 | 256 | Sí |
| NVIDIA Vulkan1 | 1.0000000000 | 1.0000000052 | 256 | Sí |
| CPU none | 1.0000000023 | 0.9999999910 | 256 | Sí |

Los tres usaron el mismo ID de perfil nativo: GGUF SHA256 2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135, runtime/dependencias SHA256 4dacb3e1a37d8cd54a673aac1e66475b317c9f9340bac2bcf3afa8a4455e4c0b, Q8_0, mean pooling, salida nativa 768, first256+L2 y contexto/batch 4096. Se verificaron ZIP oficial, exe, GGUF y 30 DLLs. La identidad del perfil excluye dispositivo, pero esto no demuestra por sí mismo igualdad numérica o calidad entre dispositivos.

Estos smoke tests demuestran protocolo y funcionamiento básico del modelo en las tres rutas. No son un benchmark, no comparan tiempos ni validan relevancia o conservación de calidad de una biblioteca real. El perfil nativo es distinto del FP32 actual y del perfil simplificado de la evaluación histórica.

## Auto por alimentación en producción

SemanticWorker consulta GetSystemPowerStatus al comenzar una solicitud, bajo su semáforo. Auto con corriente permite CUDA si el runtime la tiene disponible; Auto en batería utiliza CPU sin consultar CUDA. Las selecciones manuales CPU/CUDA conservan su comportamiento. El cambio espera estabilidad de 10 segundos y al menos 30 segundos entre cambios automáticos; sucede al comenzar una nueva solicitud, después de terminar la anterior. Un estado de alimentación desconocido conserva el anterior; al arrancar sin estado conocido elige ahorro.

Cuando cambia la política, el proceso anterior termina antes de iniciar otro. Una carga de modelo puede demorar la siguiente solicitud. El perfil de cada respuesta debe coincidir con el fijado en esa sesión: de lo contrario el lote se rechaza. El diagnóstico muestra la política y el dispositivo realmente reportado. El texto de Preferencias explica Auto, CPU/CUDA y que la integrada aún requiere completar la integración nativa.

La política general SemanticDevicePolicy, probada por separado, ya modela NVIDIA/Integrada/CPU, capacidades validadas y perfil exacto. No se conecta todavía la integrada al índice productivo: la ruta de producción sigue siendo FP32 PyTorch, que no ejecuta esa AMD con CUDA. El siguiente hito es evaluar corpus real y después habilitar un índice nativo separado con selección de dispositivo. No mostrar una recomendación como si fuera un dispositivo ya aplicado.

## Evaluación y comprobaciones

- 18 pruebas Python de selección/calibración, incluidas batería sin consulta CUDA y selección manual.
- Worker: 10 comprobaciones existentes de protocolo/recuperación, más conmutación AC/batería con reloj y proceso de fixture, estabilidad, perfil conservado, estado desconocido y CPU manual.
- Política C#: 34 comprobaciones de perfiles/capacidades/transiciones.
- Adaptador nativo: 41 comprobaciones de HTTP/proceso simulados, más los tres smoke reales anteriores.
- Evaluador: 14 pruebas sintéticas de manifiestos, hashes, cobertura, Recall/nDCG/MRR y p50/p95. Validan la herramienta, no calidad del motor.
- Preferencias: 17 comprobaciones aprobadas tras actualizar la explicación del dispositivo.
- Regresión general: 216 comprobaciones aprobadas. Primera ejecución detenida por permisos del sandbox en un renombrado temporal; repetición fuera del aislamiento aprobada.
- Publicación Release local-12 aprobada. No se ejecutaron benchmarks de rendimiento con la indexación de usuario activa.

Los resultados de corpus real, una comparación CUDA nativa/Vulkan y las mejoras de pipeline/SIMD/HNSW continúan pendientes. No se anuncia una aceleración nueva ni se ha construido un corpus humano de 80 consultas en esta entrega.

Contratos: EVALUADOR_REPRODUCIBLE.md, ADAPTADOR_LLAMA_EXPERIMENTAL.md y POLITICA_DISPOSITIVO_SEMANTICO.md. Plan completo: PLAN_ACELERACION.md.
