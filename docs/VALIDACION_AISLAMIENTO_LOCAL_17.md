# Aislamiento OCR local-17

18 de octubre de 2026, America/Cancun. Validación con imágenes y PDF sintéticos; sin corpus personal ni modelos externos.

## Implementación

`MediaOcrWorker` sustituye al lector OCR en el proceso de Scout. Cada extracción de imagen o PDF lanza un proceso propio del mismo ejecutable, oculto, con `--media-ocr-worker request.json response.json`. `App.OnStartup` resuelve este modo antes de registrar ventanas, mutex, identidad de aplicación, settings o construir MainWindow. El hijo utiliza `MediaContentReader`; el padre no crea motores OCR ni bitmaps nativos durante extracción.

El protocolo JSON usa revisión 1, nonce único y versión de extracción. La solicitud tiene máximo 64 KiB; respuesta máximo 32 MiB, profundidad JSON 32 y texto máximo 500 000 caracteres. Se verifican tamaño/fecha de fuente antes y después, perfil y versión, offsets UTF-16 y geometría finita. Solo se devuelve la respuesta después de confirmar **exit code 0**. Un hijo que escribe JSON correcto y después termina con error no publica ese texto. `ocr_worker_failed` deja visible el fallo; `media_timeout` distingue el vencimiento. Cancelar desde el llamador propaga cancelación.

El supervisor comprueba cada 100 ms memoria residente de 2 GiB y tamaño conjunto de temporales de 32 MiB + 64 KiB. Drena stdout/stderr sin almacenar contenido; aplica timeout de configuración y mata exclusivamente el árbol de su hijo al exceder límites o cancelar. El directorio temporal tiene nombre único y se borra al salir por los caminos controlados. No hay `Environment.Exit` para ocultar access violations.

La unidad aislada actual es un archivo completo: PDF de varias páginas reutiliza OCR dentro de ese hijo. Un fallo nativo allí todavía puede ocurrir, pero lo observa el supervisor y descarta su respuesta, conservando vivo Scout. No se afirma resuelto el defecto del motor nativo. El índice debe conservar el cuerpo previo ante el error recuperable del adaptador.

No es una sandbox de kernel: las cuotas son supervisión periódica, no Job Objects; tampoco existe restricción de red a nivel del sistema operativo. No se impiden todos los accesos a archivos del usuario por el hijo. Los temporales dejados por terminación abrupta del padre requieren limpieza futura por TTL.

## Evidencia ejecutada

`dotnet build src/Scout.App/Scout.App.csproj -c Release --no-restore`: correcto, cero errores. NU1900 indica consulta de vulnerabilidades NuGet indisponible; paquetes ya presentes.

`dotnet run --project tests/Scout.MediaIsolation.Checks -c Release --no-restore`: **13 comprobaciones, exit 0 del padre**.

`dotnet run --project tests/Scout.MediaIsolation.Checks -c Release --no-restore -- --app-exe C:\Work\active\Scout\Scout-dev\src\Scout.App\bin\Release\net10.0-windows10.0.19041.0\Scout.exe`: misma suite contra el ejecutable WPF de producción para extracción real, **13 comprobaciones, exit 0 del padre**.

- Tres trabajos PNG consecutivos con OCR real: reconocen SCOUT y devuelven bbox/versión, cada uno mediante hijo independiente.
- PDF escaneado sintético de una página: OCR real con evidencia ligada a página 1.
- Hijo sintético escribe respuesta válida y termina con exit 77: padre devuelve texto vacío y `ocr_worker_failed`.
- Hijo sintético devuelve nonce incorrecto: respuesta rechazada.
- Hijo sintético altera fuente durante extracción: respuesta rechazada como `source_changed`.
- Hijo sintético bloqueado: timeout supervisado, terminación y ningún texto publicado.
- Cancelación del llamador propagada y OCR continúa opt-in.

Estas comprobaciones acreditan aislamiento y aceptación del protocolo para los casos descritos, no estabilidad exhaustiva de todos los PDFs, motores OCR o idiomas instalados. `Scout.Media.Checks` se migró después a worker por defecto y se compiló sin repetir OCR. La ruta nativa directa anterior queda únicamente bajo `--unsafe-native-repro`, como reproducción opt-in del defecto; no se volvió a ejecutar y no debe confundirse con esta suite aislada.
