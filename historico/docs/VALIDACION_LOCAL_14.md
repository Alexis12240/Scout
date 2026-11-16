# Revisión local 14: búsqueda de ajustes y motor visible

17 de octubre de 2026.

## Estado comprobado antes de modificar la revisión

Scout candidata 13 estaba activo con PyTorch FP32: configuración `SemanticBackend=Pytorch`, dispositivo `Auto`, modo `Máximo rendimiento`, procesos `embedding_worker.py` propios. La captura del usuario reportaba CUDA y 6,70 fragmentos/s; no corresponde a una medición actual de llama.cpp.

La lectura SQLite con `mode=ro` y `query_only=ON` encontró dos índices independientes:

| Índice | Documentos completos | Fragmentos completos | Fragmentos pendientes |
|---|---:|---:|---:|
| FP32 | 16.066 | 96.963 | 41.296 |
| Nativo Q8, perfil v2 | 2.301 | 7.006 | 3.570 |

Son muestras puntuales mientras FP32 indexa; sus contadores pueden seguir aumentando. La existencia de ambas bases demuestra avance independiente, sin establecer por qué se seleccionó de nuevo FP32. No se atribuye ese cambio a un fallo sin evidencia.

## Cambios

- Corregir el desplazamiento entre la ayuda y el texto escrito en el buscador de ajustes, reproducido como doble aplicación de `Padding` en la plantilla WPF.
- Mostrar `Motor: PyTorch FP32` o `Motor: llama.cpp Q8 · experimental` directamente en la tarjeta de estado, además del dispositivo. No hace falta interpretar el nombre CUDA/Vulkan para reconocer el motor.
- Preparar una candidata independiente; no reemplazar archivos ni interrumpir la indexación del proceso activo.

Compilación Release y publicación win-x64 en `candidates/local-14` aprobadas. Se conservó el aviso NU1900 por consulta de vulnerabilidades NuGet no disponible. La candidata 14 no se abrió ni se aplicó sobre el proceso activo; para ver los cambios es necesario abrir esa revisión después de salir de Scout desde la bandeja.

## Prueba de uso propuesta

Una primera sesión de 10–15 búsquedas es suficiente para descubrir problemas de uso; no acredita calidad general. Usar archivos que ya estén completados en el índice elegido. Para cada consulta guardar frase exacta, archivo esperado, posición encontrada y si faltó del todo.

1. Aplicaciones y acciones: `edge`, `apariencia`, `acerca de scout` y una petición habitual en lenguaje natural.
2. Cinco archivos conocidos por contenido, evitando repetir su nombre; incluir PDF con texto, DOCX, HTML y código cuando estén disponibles.
3. Dos variantes de palabras o sinónimos para un mismo archivo.
4. Una búsqueda mientras indexa y otra después de pausar, observando respuesta del teclado y lista.
5. Pausar/reanudar y revisar que los contadores se conservan. El cambio de alimentación se aplica entre solicitudes, con estabilización; no es instantáneo.

No hace falta esperar toda la biblioteca para estos casos. La evaluación comparativa del producto sí requiere cobertura equivalente y consultas con resultados esperados: preparar al menos 80 casos reservados y medir relevancia, latencia, cancelación y retorno entre motores. Este trabajo corresponde al desarrollo, no a exigir al usuario 80 pruebas manuales.

## Prioridad de aceleración pendiente

1. Comparar tiempo de indexación completo de una muestra fija mediante la sesión nativa real, incluyendo carga, comprobación de tokens y SQLite. Los aproximadamente 15 fragmentos/s nativos calientes de local 13 fueron inferencia externa en una muestra; no son una promesa sobre toda la biblioteca.
2. Evaluar una compilación CUDA nativa frente al Vulkan fijado, y combinaciones de lotes/tokens en este hardware. Verificar artefactos y perfil, no descargar ni activar variantes sin medición. No prometer multiplicadores adicionales.
3. Optimizar preparación, transporte y persistencia solo donde el perfilado muestre coste relevante. Mantener todos los textos y rechazar entradas fuera de presupuesto; no acelerar truncando contenido silenciosamente.
4. Medir y optimizar por separado la recuperación vectorial exacta (snapshot compacto/SIMD). Un índice aproximado se evalúa solo si sigue haciendo falta; no acelera la generación de embeddings.
5. Validar calidad Q8 frente a FP32 y después fusión léxica/semántica. Imágenes, audio y vídeo siguen siendo otra etapa: este índice de Scout procesa texto.

Antecedentes: [mediciones local 13](VALIDACION_MOTOR_LOCAL_13.md) y [sesión nativa real](VALIDACION_SESION_NATIVE_013.md).

## Evidencia de alineación del filtro

Antes del cambio, `GetRectFromCharacterIndex(0)` situaba el primer carácter en x85 DIP y el placeholder en x49: desfase de 36 DIP en el componente WPF real. La plantilla aplicaba Padding en el Border exterior, aunque TextBoxBase ya lo transfiere al ScrollViewer interno; ese comportamiento está en el [código oficial WPF](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/Primitives/TextBoxBase.cs). Se quitó solo la segunda aplicación del template y se alineó el placeholder con el origen nativo del texto.

La prueba usa la página real, Inter, estilos compartidos, layout rounding y `VisualTreeHelper.SetRootDpi` sobre el árbol de pruebas. Compara la posición vacía del placeholder con el rectángulo nativo del primer carácter tras escribir:

| Escala WPF | Primer carácter | Placeholder | Diferencia física |
|---|---:|---:|---:|
| 100% | 51.00 DIP | 51.00 DIP | 0 px |
| 125% | 50.40 DIP | 51.20 DIP | 1 px |
| 150% | 51.33 DIP | 51.33 DIP | 0 px |

Renders inspeccionados en `qa-local-14/filter-empty-100.png`, `filter-text-100.png` y sus variantes `125`/`150`. Son renders WPF a los DPI indicados; no se cambió la escala de Windows ni se abrió la candidata 13. Las entradas ordinarias de atajo, ejecutable y modelo se midieron también: x13 DIP, correspondiente a una sola aplicación de padding/borde/inset nativo. QueryBox principal usa Padding=0 y conserva su origen.

`Scout.Preferences.Checks`: 26 comprobaciones aprobadas. `Scout.Theme.Checks`: seis paletas aprobadas, incluidos contraste, recursos dinámicos y selección de texto. Se mostraron avisos NU1900 de la consulta de vulnerabilidades previamente almacenada en NuGet, sin errores de prueba. No se modificaron opciones del motor ni datos reales durante esta corrección.
