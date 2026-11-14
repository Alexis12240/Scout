# Canal público de Scout — 13 de noviembre de 2026

El repositorio de distribución es [Alexis12240/Scout-releases](https://github.com/Alexis12240/Scout-releases).
El repositorio `Alexis12240/Scout` continúa privado. Se publicaron únicamente
README, clave pública y dos descriptores firmados sin oferta de versión.
No se publicaron código fuente, instaladores, modelos, perfiles ni credenciales.

## Cliente conectado

`PublicUpdateChannel.cs` fija la URL de `channels/stable.json` o
`channels/preview.json` sobre raw.githubusercontent.com y la clave pública SPKI.
Las versiones alpha usan Preview; versiones finales usan Stable. El cliente
no requiere cuenta ni token de GitHub. La política Avisar/Manual se conserva.
Se mantienen comprobaciones fuera de WPF, cancelación, timeout y 64 KiB máximos,
sin redirecciones ni cookies. Un error de HTTP, firma o caducidad es un fallo de
consulta, nunca una afirmación de que la instalación está actualizada.

`ScoutSignedFeed` verifica RSA-PSS/SHA-256 sobre los bytes exactos del payload
antes de interpretarlo. Valida producto, canal, esquema, fecha y caducidad;
después valida el descriptor de versión existente. Un canal firmado sin oferta
es válido y significa que no se ofrece una actualización. HTTP 204 sin firma no
es válido en producción. La UI dice que no hay oferta, sin fingir una descarga.
Ambos canales públicos se consultaron por HTTPS y sus firmas se verificaron.

## Publicación y custodia

`tools/Scout.ReleaseChannel` permite `init`, `sign` y `verify`. La clave privada
`Scout.PublicUpdates.RSA3072.v1` se creó como clave RSA de 3072 bits no exportable
en el almacén CNG de la cuenta Windows actual. La aplicación sólo incorpora la
clave pública; nunca accede a la clave privada. El inicializador no sobrescribe
canales existentes. No se imprime material privado ni se guarda en Git.

Para ofrecer una versión: validar el paquete y sus licencias, publicar el
instalador y notas, escribir el descriptor real con tamaños/hashes, ejecutar
`sign Preview release.json preview.json`, verificarlo y publicar ese archivo
en el repositorio público. Las versiones preliminares se rechazan en Stable.
Los metadatos caducan tras 180 días; deben renovarse con la misma clave al
publicar. Antes de migrar la cuenta o computadora hay que planificar la custodia
y rotación de la clave. La sustitución de la clave pública requiere una versión
del cliente; no se acepta una clave nueva enviada por el propio feed.

La firma de metadatos autentica la oferta y sus hashes; no es una firma
Authenticode del instalador ni elimina por sí misma las advertencias de Windows.
La publicación del primer instalador sigue pendiente. El cliente actual avisa y
abre sus notas por acción del usuario; no descarga ni ejecuta un instalador en
silencio. El adaptador de aplicación automática al instalador sigue separado.

GitHub limita cada activo de release a menos de 2 GiB; la futura entrega deberá
respetar ese límite o separar sus componentes. [Documentación de releases](https://docs.github.com/en/repositories/releasing-projects-on-github/about-releases).
