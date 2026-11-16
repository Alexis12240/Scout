# Dependencias de Scout 0.10

Las licencias redistribuidas se conservan en `docs/licenses`. Paquetes directos y transitivos:

- Microsoft.Data.Sqlite 10.0.13: MIT. https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.13
- Microsoft.Data.Sqlite.Core 10.0.13: MIT. https://www.nuget.org/packages/Microsoft.Data.Sqlite.Core/10.0.13
- Microsoft.Web.WebView2 1.0.2903.40: LICENSE.txt. https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40
- NAudio.Core 2.2.1: MIT. https://www.nuget.org/packages/NAudio.Core/2.2.1
- NAudio.Wasapi 2.2.1: MIT. https://www.nuget.org/packages/NAudio.Wasapi/2.2.1
- PdfPig 0.1.9: Apache-2.0. https://www.nuget.org/packages/PdfPig/0.1.9
- SQLite 3.53.4: LICENSE.txt. https://www.nuget.org/packages/SQLite/3.53.4
- SQLitePCLRaw.bundle_e_sqlite3 3.0.5: Apache-2.0. https://www.nuget.org/packages/SQLitePCLRaw.bundle_e_sqlite3/3.0.5
- SQLitePCLRaw.config.e_sqlite3 3.0.5: Apache-2.0. https://www.nuget.org/packages/SQLitePCLRaw.config.e_sqlite3/3.0.5
- SQLitePCLRaw.core 3.0.5: Apache-2.0. https://www.nuget.org/packages/SQLitePCLRaw.core/3.0.5
- SQLitePCLRaw.provider.e_sqlite3 3.0.5: Apache-2.0. https://www.nuget.org/packages/SQLitePCLRaw.provider.e_sqlite3/3.0.5
- System.Management 10.0.13: MIT. https://www.nuget.org/packages/System.Management/10.0.13
- Microsoft.Web.WebView2.Core 1.0.2903.40: Ver ficha oficial. https://www.nuget.org/packages/Microsoft.Web.WebView2.Core/1.0.2903.40
- Microsoft.Web.WebView2.WinForms 1.0.2903.40: Ver ficha oficial. https://www.nuget.org/packages/Microsoft.Web.WebView2.WinForms/1.0.2903.40
- Microsoft.Web.WebView2.Wpf 1.0.2903.40: Ver ficha oficial. https://www.nuget.org/packages/Microsoft.Web.WebView2.Wpf/1.0.2903.40

Inter 4.1: SIL Open Font License. Archivos TTF estáticos integrados; licencia en `licenses/Inter-LICENSE.txt`. https://github.com/rsms/inter


Iconos de controles: Lucide (ISC), Tabler (MIT); SVG originales y licencias incluidos. Las geometrías WPF derivan de esos SVG.

Módulo opcional (no incluido como binarios en el ZIP): Python 3.12, PyTorch CPU 2.14.1, torchvision CPU 0.29.1, sentence-transformers 6.1.0, transformers 5.19.0, huggingface-hub 1.33.0, NumPy 2.5.4, Pillow 12.3.0 y httpx[socks] 0.28.1. El instalador usa los repositorios oficiales de PyTorch y PyPI. Torchvision se necesita para importar el procesador de la biblioteca aunque se desactiven los codificadores de imagen/audio.

Modelo opcional descargado en primer uso: google/embeddinggemma-2 (Apache-2.0), revisión fijada en semantic/model-lock.json. Pesos y entorno virtual no se redistribuyen dentro del paquete Scout.

Instalador: NSIS 3.09, Modern UI 2. Código del asistente en installer/Scout.nsi; licencia de NSIS y componentes en docs/licenses/NSIS.txt. Python y pesos del modelo siguen siendo opcionales, no se incluyen en ScoutSetup.
