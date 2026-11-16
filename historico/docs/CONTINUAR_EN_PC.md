# Continuar Scout en la PC · entrega 0.11.1

> Guía histórica de 0.11.1. La continuación vigente de CORE01 está en [Estado actual](ESTADO_ACTUAL.md). No usar los estados de implementación de este corte para determinar lo que falta hoy.

Leer primero docs/OBJETIVOS_0_11_1.md y docs/VALIDACION_0_11_1.md, después docs/OBJETIVOS_0_11.md. La versión instalada y el origen de fuentes deben confirmarse antes de editar.

Datos del usuario: %LOCALAPPDATA%\Scout. Instalación: %LOCALAPPDATA%\Programs\Scout. Modelo en HF_HUB_CACHE/HF_HOME o caché de usuario de Hugging Face. No borrar bases, modelos, índices, cachés compartidas ni entorno CUDA para diagnosticar.

Prioridades acordadas para inspección directa:
1. Cronometrar apertura tras instalar y apertura posterior; copiar Progreso y diagnóstico (Loaded/apps/SQLite). Inspeccionar procesos e IO del arranque.
2. Reproducir ajustes con barra vacía, Favoritos/Frecuentes y navegación por teclado. Confirmar ausencia de ficha lateral automática en apps/comandos.
3. Probar PDF concreto y pellizco del touchpad, Ctrl+rueda, desplazamiento y monitores DPI/negativos.
4. Capturar el borde blanco persistente y estado real de Acrylic; no cerrar este fallo sin evidencia.
5. Desglosar index.sqlite, semantic.sqlite y WAL (captura de 0.11: índices 3,2 GiB, entorno 3,4 GiB, modelo compartido 2,3 GiB, app 37,9 MiB). Medir tablas y espacio libre antes de proponer compactación.
6. Verificar iconos anclados, tecla Windows y render/códecs. Medir semántica real en GPU; conservar perfiles e índices. Motor cuantizado pendiente de comparación controlada.

Los favoritos aprenden de aperturas en Scout; no hay observación global de aplicaciones. PDF nativo limita la extracción textual previa a 500 páginas. El procesamiento progresivo semántico usa fragmentos, no páginas. La firma del instalador está aplazada.
