# Dependencias trasladables de CORE01

Cambio del 23 de octubre de 2026. No constituye aceptación de CORE01 ni un instalador nuevo.

## Contrato

Si faltan rutas explícitas en las preferencias, Scout busca primero
`runtime/scout-runtime.json` junto al ejecutable. El manifiesto versión 1 contiene
`RuntimePath` y `ModelPath` relativos a su propia carpeta. Solo si no existe ese
manifiesto se conserva el descubrimiento histórico de `.evaluation`. Un paquete
presente pero inválido produce un error concreto; no elige otra caché silenciosamente.
Las rutas explícitas conservan precedencia. El descubrimiento no ejecuta código,
no acredita los pesos y no modifica preferencias o bases de datos.

`media-tools.json` y `speech-tools.json`, junto al GGUF, admiten rutas relativas a
su carpeta y mantienen las rutas absolutas de perfiles anteriores. Se comprueban
estructura, límite de lectura, nombres y hashes de dependencias. Las rutas relativas
no admiten escapes ni enlaces. Los lectores y el worker siguen verificando hashes
antes de ejecutar los artefactos: el inventario de traslado no reemplaza esa barrera.

No cambian el modelo, dimensiones, prompts, normalización, política de ranking ni
esquema de índices. Se conserva incluso la grafía de los hashes FFmpeg usada por el
perfil multimedia anterior. La versión de extracción ASR histórica incluye rutas y
puede requerir actualizar sus derivados al cambiar una configuración; no se promete
que todo cambio de ubicación sea invisible para cada contrato anterior.

## Preparación sin cachés externas

`semantic/runtime-lock.json` fija versiones, orígenes, hashes y licencias declaradas.
`tools/Prepare-Core01Runtime.py` requiere Python 3.11+ como herramienta de preparación,
no durante el uso de Scout. Importa descargas existentes y verifica sus hashes contra
ese contrato. No descarga ni ejecuta modelos, no instala y no elimina los originales.

En una carpeta de entradas, colocar los archivos con los nombres `File` del lock.
Para FFmpeg/ffprobe hacen falta los ejecutables concretos fijados; el enlace de Gyan
es su procedencia, no una URL inmutable de descarga. No se sustituye el hash para
aceptar otra versión. Las descargas sujetas a condiciones del proveedor deben obtenerse
por el procedimiento correspondiente. El lock no demuestra que esos enlaces estén
actualmente disponibles ni aporta por sí solo el cumplimiento de redistribución.

```powershell
python tools/Prepare-Core01Runtime.py prepare --inputs C:\Scout-Entradas --destination C:\Scout-Dependencias\runtime --with-media --with-speech
python tools/Prepare-Core01Runtime.py verify C:\Scout-Dependencias\runtime
```

La preparación conserva completos los ZIP verificados de llama.cpp, Poppler y
whisper, incluyendo datos, fuentes y avisos que aporte cada distribución. Produce
manifiestos relativos y un inventario de cada archivo. Solo publica la carpeta final
tras verificarla; un error descarta su staging. Rechaza destinos existentes para no
sobrescribir una dependencia en uso. `verify` comprueba transferencia/deriva contra
el inventario local; no es una firma ni una auditoría de licencias.

Sin `--with-media` se prepara solo inferencia multimodal. Sin `--with-speech` no se
incluye la transcripción complementaria. Preparar ASR no lo activa en preferencias.
Ninguno de esos modos parciales acredita toda la entrega multimedia.

La carpeta puede permanecer como una dependencia compartida propiedad de Scout,
configurando sus rutas explícitas, o estar junto al ejecutable para descubrimiento
automático. No se copia automáticamente a cada candidata o instalador. Antes de
redistribuir un paquete hay que incorporar las licencias, condiciones y fuentes
correspondientes a los artefactos reales. El paquete actual no incluye esos pesos.

## Validación reproducible

Con .NET SDK 10 y Python 3.11+, desde Fuentes:

```powershell
python tools/Validate-Core01Portable.py --output .evaluation/portable-validation
```

El runner ejecuta las pruebas de distribución, sesiones, búsqueda híbrida y
recuperación y compila WPF/multimedia sin generar la DLL de Rust. Guarda logs,
versión de SDK, hash de fuentes y límites. La suite CORE01 completa requiere Windows;
su aserción de identidad fuerte también falla en el snapshot original bajo Linux.

Las pruebas nuevas usan artefactos sintéticos: comprueban traslado, integridad,
compatibilidad de rutas explícitas y errores, no la calidad del modelo ni que los
binarios Windows reales funcionen en un PC limpio. Faltan el aprovisionamiento real
con los pesos, licencias completas, NTFS/Rust, visores, arranque, actualización y
rollback; la sesión de aceptación del plan sigue pendiente.
