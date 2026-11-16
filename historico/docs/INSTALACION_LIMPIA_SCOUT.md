# Scout 0.12.0: paquete unificado e instalación limpia

Esta entrega prepara una sola versión de Scout para Windows x64. No ejecuta la
desinstalación de versiones anteriores ni borra datos. La aceptación completa de
CORE01, relevancia y estabilidad prolongada continúa abierta.

## Contenido de la entrega

- Panel de instalación y motor transaccional; aplicación, servicio NTFS y DLL Rust.
- .NET incluido: no hace falta instalar el SDK, Rust o Python para usar Scout.
- Runtime llama.cpp fijado, EmbeddingGemma 2 Q8_0 y su proyector; mismo modelo y
  contrato de 256 dimensiones normalizadas. No se convierten índices existentes.
- FFmpeg/ffprobe, Poppler completo y sus licencias, Whisper y modelo base.
- Instaladores offline oficiales de WebView2 x64 y VC++ x64, con hashes y firmas
  Microsoft comprobados. Sólo se ejecutarán si hacen falta, durante el paso posterior.
- Fuentes recuperables, inventario de integridad, comprobaciones y guía de instalación.

Las dependencias del producto están bajo `payload/runtime`, con manifiestos relativos.
El payload no necesita las carpetas `.evaluation`, Descargas, Scout_Prueba ni las
candidatas anteriores. El sistema operativo y los idiomas OCR instalados siguen
siendo componentes de Windows. No se incluyen documentos, índices, preferencias,
historial de búsqueda ni datos personales en el ZIP de instalación.

El instalador sólo admite los tres pesos oficiales, en rutas exactas y con longitud
y SHA-256 fijados en su contrato integrado. No adquiere autoridad sobre otros modelos
o carpetas de datos. Los controles de hashes, enlaces, archivos ajenos, rollback y
recuperación siguen activos.

## Nombre y destino

El nombre visible es **Scout** y la versión de bandeja se obtiene del ensamblado.
El destino predeterminado es `%LOCALAPPDATA%\Programs\Scout`.
Se eliminó el fallback que abría otra instalación `Scout.Native` cuando encontraba
una carpeta antigua sin marcador. Ahora esa situación debe resolverse explícitamente.
Se mantienen reconocidas las rutas históricas para proteger la compatibilidad;
ninguna ruta existente se borra ni se adopta silenciosamente.

En el equipo revisado hay una instalación antigua en `Programs\Scout`, otra activa
en `Programs\Scout.Native`, inicio automático hacia `Scout-dev\candidates\core01`
y accesos de Escritorio/Inicio hacia `Scout-dev\app`. Sus DLL no son iguales.
Esa mezcla se corregirá durante la transición, conservando un respaldo y sin borrar
la carpeta de datos.

## Orden para el paso posterior de instalación

1. Verificar el ZIP y conservar una copia comprobada en Drive. No ejecutar aún una
   desinstalación mientras la limpieza del otro chat está trabajando con las mismas rutas.
2. Salir de Scout desde su menú y esperar que terminen sus workers. Preparar y comprobar
   un respaldo consistente de `%LOCALAPPDATA%\Scout`, incluidas las bases WAL: copiar
   sólo los archivos `.sqlite` de un proceso vivo no crea un respaldo consistente.
3. Exportar los destinos de accesos e inicio automático. Desinstalar las versiones
   registradas y retirar sólo sus binarios/accesos comprobados, conservando datos,
   modelos y fuentes. No tratar un recibo NTFS como evidencia de servicio reemplazado.
4. Extraer una sola copia del paquete. Si faltan WebView2 o VC++, usar los instaladores
   firmados de `prerrequisitos`; no es necesario actualizarlos si ya funcionan.
5. Abrir `INSTALAR.cmd`, comprobar el destino Scout y completar la autorización del
   componente NTFS. Scout y su panel permanecen sin elevar; el servicio separa privilegios.
6. Corregir explícitamente la entrada antigua HKCU Run y los accesos de Scout para que
   apunten al nuevo destino. La protección del instalador sobre entradas personalizadas
   es deliberada y no debe quitarse para ocultar el aviso.
7. Probar arranque de una sola instancia, reinicio de Windows, búsquedas propias,
   apertura/visores, modelo, NTFS y recursos. Sólo después retirar las extracciones y
   candidatas reemplazadas que tengan recuperación verificada.

La instalación conserva las preferencias existentes y no activa OCR/ASR o aprendizaje
de consultas por el mero hecho de incluir dependencias. Los modelos empaquetados se
descubren cuando faltan rutas explícitas; las rutas elegidas por el usuario conservan
su prioridad y deberán revisarse si apuntan a una carpeta que se pretende retirar.

## Evidencia y límites

El bloque anterior validó comandos Windows, calculadora/portapapeles, filtros visibles,
inspección de extracción y continuidad de eventos/cursor del servicio NTFS. Ver
`CONTINUIDAD_WINDOWS_2026-10-28.md`.

Esta consolidación añade 25 comprobaciones de pesos y mantiene las anteriores:
112 comprobaciones del motor de instalación. Se ejecutó el worker del payload
completo: texto e imagen dieron vectores finitos y normalizados de 256 dimensiones;
el worker terminó correctamente. FFmpeg convirtió un WAV sintético, Poppler renderizó
un PDF sintético y Whisper respondió a `--help`. No se presenta eso como aceptación
de ASR real, GPU, documentos propios, OCR/PDF mixto o uso prolongado.

Los informes de la entrega distinguen la instalación/reparación transaccional en
fixture de la instalación efectiva con UAC, inicio automático y accesos de este PC.
Esa segunda operación sigue reservada al paso posterior solicitado por el usuario.

La prueba real de instalación y reparación terminó correctamente: 1.387 archivos,
2.094.374.125 bytes por pasada y 2.774 verificaciones SHA-256 posteriores. Ambos
commits conservaron el contador completo y no dejaron limpieza diferida.
Manifiesto del payload: `D66F9B17BC45E7036774E25A1ED820B63F6C67955ACCB3EA6E5BC05D45767CD1`.
La suite de distribución pasó 29 comprobaciones adicionales de reubicación y manifiestos.

## Respaldo y limpieza

La revisión de C: encontró 50 ZIPs y varias generaciones de Scout, con rutas
inaccesibles y enlaces excluidos del censo. Los backups grandes no se consideran
duplicados por tamaño o fecha: hay bases iguales de longitud con hashes distintos.
El otro chat conserva la responsabilidad de la limpieza general; este bloque
conserva fuentes, paquete y dependencias. La carpeta Drive existente se reutiliza;
no se vuelven a subir los quince ZIPs históricos ya verificados.

Las fuentes se publican en una rama nueva del repositorio privado, partiendo de
`integration/windows-local-2026-10-28`, sin reescribir `main`. El ZIP de uso personal
se mantiene separado de Git: no se suben pesos, bases, instaladores o credenciales
al historial de fuentes.
