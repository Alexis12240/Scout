# Ramas pendientes de integrar y subir — 17 de noviembre de 2026

Estado de GitHub al escribir esto: `origin/main` y `origin/fix/2026-11-12-incidencias`
están en `3036c17` («Read new and changed files first…»). Todo lo anterior ya está
publicado. Nada de lo listado abajo está en GitHub todavía.

## 1. `claude/scout-ui-on-fable` — lista para integrar

Rama lineal sobre `3036c17` (avance rápido, sin conflictos con `main`):

| Commit | Contenido |
|---|---|
| `68399e4` | Lectura de contenido durante los barridos y turnos encadenados; documento de metas |
| `6ebe6e2` | Instalador: icono en la barra de tareas y barra de avance estable; tarjeta de contenido más clara en Estado |
| `706ad12` | Mascota del instalador con el mismo modelo de reacciones que la app |
| `f099d79` | Panel de desinstalación y reparación (conservar datos / borrar datos con confirmación / reparar) |
| `21a4960` | Actualizador del diseño v3.5: descarga y verificación firmada, «Reiniciar y actualizar», instalador en modo `--update` |
| `923ad38` | Animaciones aprobadas de los Bloques 1 y 2 en el modelo compartido de la mascota |
| (siguiente) | Reposo del Bloque 3 · B «curiosidad natural» |
| (este documento) | Guía de integración |

Integración sugerida:

```powershell
git switch main
git merge --ff-only claude/scout-ui-on-fable
pwsh tools/Run-ScoutChecks.ps1 -IncludeDesktop -IncludePython
git push origin main
```

Si también se mantiene `fix/2026-11-12-incidencias` al día:
`git branch -f fix/2026-11-12-incidencias main` y `git push origin fix/2026-11-12-incidencias`.

## 2. `claude/ui-polish-6f8681` — pulido de interfaz (en curso)

Sesión «Pulido de interfaz de Scout». Parte de `706ad12`. Toca páginas de
Preferencias (Semántica, avanzado del motor), «Acerca de Scout», textos del lanzador,
Almacenamiento y Estado. No toca instalador, actualizador ni mascota.

Integrar **después** de la rama 1:

```powershell
git switch main
git merge claude/ui-polish-6f8681
```

Choques esperables y cómo resolverlos:

- `src/Scout.Core/UiStrings.cs`: ambas ramas añaden filas en zonas distintas; conservar
  las dos. Si el pulido cambió textos, conservar su versión.
- `tests/Scout.Localization.Checks/golden.tsv`: no resolver a mano; tras el merge
  ejecutar `dotnet run --project tests/Scout.Localization.Checks -- --write-golden`
  y revisar el diff.
- `src/Scout.App/Diagnostics.cs` y `StatusView.xaml`: revisar que se conserve la
  ocultación de la barra superior de Estado (rama 1) junto con los textos nuevos.

Luego volver a correr el conjunto completo antes de `git push`.

## 3. Pendientes que no son ramas

- Bloque 3 de animaciones: el usuario eligió B «curiosidad natural» (17-nov-2026),
  ya integrada. El saludo y la aparición siguen sin diseño propio (ensanchan los ojos).
- Aceptación en Windows: reinicio con `--background` sin destello, consumo en reposo,
  MFT/USN de extremo a extremo, relevo de teclado con solape, actualizador con una
  publicación real del canal Preview y desinstalación/reparación reales.
- `Scout.DocumentInspection.Checks` y `Scout.NativePriority.Checks` necesitan Modo de
  desarrollador para ejecutarse completas.
