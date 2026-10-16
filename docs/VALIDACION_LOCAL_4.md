# Candidata local 4: acciones, estado y apariencia

15 de octubre de 2026, hora de Cancún. Ejecutable: `candidates/local-4/Scout.exe`.

## Comportamiento entregado

- Buscar `diagnóstico`, `favoritos`, `apariencia`, `almacenamiento`, `máximo`, `equilibrado`, `económico` o `pausar semántica` permite ejecutar acciones de Scout desde los resultados. Categoría Scout separada de los comandos de Windows; los modos muestran si están seleccionados. Pausa/reanudación se ofrecen según el estado de la tarea.
- Apariencia abre directamente la sección correspondiente. El botón de Opciones se conserva.
- Los cambios directos de modo se guardan; si hay una tarea o consulta semántica, se solicita terminarla antes de cambiar. No se activa la semántica ni se cambia de dispositivo silenciosamente.
- Indicador de estado de 28 DIP junto a Opciones. Actividad detallada en tooltip y nombre accesible; barra pequeña durante tareas, pausa indicada y marca de reposo. El indicador abre el estado sin ocupar espacio con un texto largo.
- Estado organizado en archivos, búsqueda por significado, motor/recursos y tiempos. Detalles técnicos plegados, informe completo copiable y acciones visibles según la tarea. CPU activa se distingue de la política Auto/CPU/CUDA elegida.
- Reaplicar el efecto de fondo al mostrar, activar, desactivar y habilitar/deshabilitar la ventana. Evitar el repintado nativo del borde en WM_NCACTIVATE, conservando el manejo de activación mediante DefWindowProc con lParam=-1.

## Evidencia y límites

- Los ajustes reales leídos antes de probar: UseBackdrop=true, BackdropTint=30, SemanticDevice=Auto y Máximo rendimiento. La preferencia está guardada; no se justificaba sustituirla por un valor predeterminado.
- 141 comprobaciones Core aprobadas, incluidas nueve nuevas sobre descubrimiento y estado de las acciones. Un primer intento restringido falló al renombrar un archivo temporal; la ejecución con permisos normales pasó.
- 16 pruebas Python aprobadas.
- Verificación WPF fuera de pantalla del menú, superficies de arrastre y página de estado en anchos de 570/700 DIP; informe técnico inicialmente plegado y acciones visibles. Render inspeccionado.
- Publicación Release win-x64 aprobada. Durante una restauración previa no se pudo consultar la información de vulnerabilidades de NuGet (NU1900); la restauración final del destino win-x64 terminó sin ese aviso.
- Respaldo de configuración y bases SHA-256 verificado en `C:\Work\active\Scout\backups\2026-10-15_212210`.
- Candidata 4 iniciada desde su carpeta y comprobada como Responding=true. No se sustituyó la instalación cotidiana.

La transparencia, el marco en diálogos, el comportamiento al cambiar de foco y la interacción real de las nuevas acciones requieren aceptación de Alexis en la ventana. No se afirma que el borde blanco haya desaparecido por haber compilado ni por el render fuera de pantalla.

## Evaluación del motor alternativo

Herramienta reproducible: tools/compare_embedding_backends.py. Binario oficial llama.cpp b11671 Vulkan y GGUF Q8_0 de una revisión fijada, descargados a .evaluation y comprobados por SHA-256; enlaces/huellas en tools/prepare_llama_evaluation.ps1. La carpeta de evaluación no forma parte del instalador ni del índice de usuario.

Se ejecutaron ocho documentos sintéticos y cuatro consultas, primero PyTorch FP32 y después el servidor nativo; cada consulta usó el mismo backend que sus documentos. El servidor se limitó a 127.0.0.1 y se terminó en finally. Los vectores no se mezclaron ni se escribió en bases de Scout.

| Medida de esta muestra | PyTorch FP32 / CUDA RTX 3060 | llama.cpp Q8 / Vulkan1 (RTX 3060) |
| --- | ---: | ---: |
| Documentos/fragmentos por segundo | 10,68 | 22,27 |
| Mediana de cuatro consultas, ms | 65,60 | 17,25 |
| Resultado esperado en primera posición | 3 de 4 | 3 de 4 |

Ambos recuperaron Vivienda, Firmware y GPU correctamente. Ambos devolvieron Vivienda antes de Presupuesto en la cuarta consulta. El JSON completo está en COMPARACION_MOTORES_LOCAL_4.json. Los tiempos PyTorch son los de codificación informados por el worker; los nativos incluyen HTTP local y conversión del resultado. No incluyen carga inicial ni indexación completa.

Una sola tanda, corpus pequeño y repetitivo, distinta precisión/runtime y distinta revisión del artefacto no permiten concluir equivalencia de calidad, compatibilidad de vectores ni aceleración general de dos veces. El perfil nativo registra SHA del GGUF, truncado a primeras 256 dimensiones y normalización L2; el perfil FP32 conserva su identidad anterior. Hace falta una colección más representativa antes de habilitar el backend alternativo para índices reales. La candidata 4 todavía utiliza PyTorch para los datos de usuario; llama.cpp está preparado y medido como alternativa de evaluación.

Referencia técnica del marco: https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-ncactivate
