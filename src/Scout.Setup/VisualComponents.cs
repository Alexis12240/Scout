// Visual components from the supplied native Scout Setup design.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Ellipse = System.Windows.Shapes.Ellipse;
using ShapePath = System.Windows.Shapes.Path;

namespace Scout.Setup
{
    internal static class ScoutTheme
    {
        private static readonly Dictionary<string, string[]> Colors = new Dictionary<string, string[]> {
            {"WindowSurface", new[] {"#FBFAFF", "#11131E"}},
            {"FrameStroke", new[] {"#DDD9E8", "#464057"}},
            {"GradStart", new[] {"#F1EAFE", "#241D35"}},
            {"GradMid", new[] {"#FCFAFF", "#191724"}},
            {"GradEnd", new[] {"#FFFFFF", "#131521"}},
            {"DecorFirst", new[] {"#FFFFFF", "#5F537E"}},
            {"DecorSecond", new[] {"#DFCBFD", "#594477"}},
            {"DecorThird", new[] {"#F4E9FD", "#45345F"}},
            {"HeadingBrush", new[] {"#14243D", "#F7F4FF"}},
            {"HeaderBrush", new[] {"#1B2740", "#F5F0FF"}},
            {"BodyBrush", new[] {"#69738B", "#B9B4CC"}},
            {"MutedBrush", new[] {"#858098", "#AAA4C0"}},
            {"CaptionBrush", new[] {"#4F5870", "#CEC6E0"}},
            {"SmallMutedBrush", new[] {"#9295A8", "#9F98B5"}},
            {"StrongBrush", new[] {"#19253B", "#F2ECFF"}},
            {"ChromeBrush", new[] {"#28344A", "#E9E4F8"}},
            {"SecondarySurface", new[] {"#FCFBFF", "#262337"}},
            {"SecondaryText", new[] {"#243047", "#EFEAFB"}},
            {"PanelBorder", new[] {"#DED8EC", "#4B435C"}},
            {"FieldSurface", new[] {"#FFFFFF", "#211F30"}},
            {"FlyoutSurface", new[] {"#FFFEFF", "#252238"}},
            {"InputText", new[] {"#656B80", "#C9C2DB"}},
            {"DividerBrush", new[] {"#EAE5F0", "#393347"}},
            {"TrackBrush", new[] {"#E7E3EF", "#3A3549"}},
            {"ChoiceSelected", new[] {"#F7F3FC", "#393049"}},
            {"ChoiceHover", new[] {"#F2EEFA", "#40334F"}},
            {"SecondaryHover", new[] {"#F2EEFA", "#302C45"}},
            {"SecondaryPressed", new[] {"#E6DFF5", "#3A3552"}},
            {"SecondaryHoverBorder", new[] {"#C9C0DE", "#645A7A"}},
            {"OptionHover", new[] {"#F2EEFA", "#342F49"}},
            {"OptionPressed", new[] {"#E6DFF5", "#3F3958"}},
            {"ChromeHover", new[] {"#EDE8F8", "#2F2B42"}},
            {"ChromePressed", new[] {"#E0D8F2", "#3A3550"}},
            {"FlyoutBorder", new[] {"#CBC3DF", "#5A5170"}}
        };

        internal static bool Dark { get; private set; }

        private static bool ReadWindowsDarkMode()
        {
            try
            {
                object value = Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1);
                return Convert.ToInt32(value, CultureInfo.InvariantCulture) == 0;
            }
            catch { return false; }
        }

        internal static bool RefreshFromWindows()
        {
            bool dark = ReadWindowsDarkMode();
            bool highContrast = SystemParameters.HighContrast;
            if (Application.Current.Resources.Contains("WindowSurface") &&
                Application.Current.Resources.Contains("GlassFrameBorder") &&
                dark == Dark)
                return false;
            Dark = dark;
            foreach (KeyValuePair<string, string[]> entry in Colors)
                Application.Current.Resources[entry.Key] =
                    entry.Key.StartsWith("Grad", StringComparison.Ordinal)
                    ? (object)(Color)ColorConverter.ConvertFromString(entry.Value[dark ? 1 : 0])
                    : (object)(Brush)new BrushConverter().ConvertFromString(entry.Value[dark ? 1 : 0]);

            ApplyLiquidGlassTokens(dark, highContrast);
            return true;
        }

        private static void ApplyLiquidGlassTokens(bool dark, bool highContrast)
        {
            if (highContrast)
            {
                Application.Current.Resources["GlassFrameBorder"] = Application.Current.Resources["FrameStroke"];
                Application.Current.Resources["GlassCardBorder"] = Application.Current.Resources["PanelBorder"];
                Application.Current.Resources["GlassRimTop"] = Brushes.Transparent;
                Application.Current.Resources["GlassPolishOverlay"] = Brushes.Transparent;
                return;
            }

            Application.Current.Resources["GlassFrameBorder"] = dark
                ? CreateFrozenLinear(new Point(0, 0), new Point(0, 1),
                    (Color.FromArgb(0x4E, 0xE3, 0xF3, 0xFF), 0.0),
                    (Color.FromArgb(0x28, 0xA8, 0xBE, 0xDC), 0.35),
                    (Color.FromArgb(0x38, 0x46, 0x40, 0x57), 1.0))
                : CreateFrozenLinear(new Point(0, 0), new Point(0, 1),
                    (Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0xD8, 0xDD, 0xD9, 0xE8), 0.45),
                    (Color.FromArgb(0xE0, 0xC9, 0xC0, 0xDE), 1.0));

            Application.Current.Resources["GlassCardBorder"] = dark
                ? CreateFrozenLinear(new Point(0, 0), new Point(0, 1),
                    (Color.FromArgb(0x42, 0xE3, 0xF3, 0xFF), 0.0),
                    (Color.FromArgb(0x2A, 0x4B, 0x43, 0x5C), 1.0))
                : CreateFrozenLinear(new Point(0, 0), new Point(0, 1),
                    (Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0xE0, 0xDE, 0xD8, 0xEC), 1.0));

            Application.Current.Resources["GlassRimTop"] = dark
                ? CreateFrozenLinear(new Point(0, 0), new Point(1, 0),
                    (Color.FromArgb(0x00, 0xE3, 0xF3, 0xFF), 0.0),
                    (Color.FromArgb(0x52, 0xE3, 0xF3, 0xFF), 0.5),
                    (Color.FromArgb(0x00, 0xE3, 0xF3, 0xFF), 1.0))
                : CreateFrozenLinear(new Point(0, 0), new Point(1, 0),
                    (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), 0.5),
                    (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));

            Application.Current.Resources["GlassPolishOverlay"] = dark
                ? CreateFrozenLinear(new Point(0, 0), new Point(0, 1),
                    (Color.FromArgb(0x24, 0xDC, 0xF3, 0xFF), 0.0),
                    (Color.FromArgb(0x08, 0xBD, 0xD8, 0xFF), 0.06),
                    (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.22),
                    (Color.FromArgb(0x18, 0x0A, 0x0D, 0x18), 0.84),
                    (Color.FromArgb(0x16, 0xF8, 0xFD, 0xFF), 1.0))
                : CreateFrozenLinear(new Point(0, 0), new Point(0, 1),
                    (Color.FromArgb(0x5A, 0xFF, 0xFF, 0xFF), 0.0),
                    (Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF), 0.07),
                    (Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.22),
                    (Color.FromArgb(0x0C, 0x1E, 0x29, 0x3B), 0.86),
                    (Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF), 1.0));
        }

        private static LinearGradientBrush CreateFrozenLinear(
            Point start, Point end, params (Color Color, double Offset)[] stops)
        {
            LinearGradientBrush brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
            foreach ((Color color, double offset) in stops)
                brush.GradientStops.Add(new GradientStop(color, offset));
            brush.Freeze();
            return brush;
        }
    }

    // Independiente del DPI y del color: adapta solo tipografía y altura de
    // botones. Las bases se capturan una vez, por lo que cambiar Windows del
    // 100 % al 150 % y volver NO acumula escalados sucesivos.
    internal sealed class ScoutAccessibility
    {
        private readonly Dictionary<TextBlock, double> labels = new Dictionary<TextBlock, double>();
        private readonly Dictionary<Control, double> controls = new Dictionary<Control, double>();
        private readonly Dictionary<TextBlock, double> lines = new Dictionary<TextBlock, double>();
        private readonly Dictionary<Button, double> heights = new Dictionary<Button, double>();
        private readonly HashSet<DependencyObject> visited = new HashSet<DependencyObject>();
        private static bool winRtProbed;
        private static object uiSettings;
        private static PropertyInfo uiScaleProperty;
        private double applied = -1;

        internal ScoutAccessibility(DependencyObject root) { Collect(root); }

        private void Collect(DependencyObject node)
        {
            if (node == null || !visited.Add(node)) return;
            TextBlock text = node as TextBlock;
            if (text != null)
            {
                labels[text] = text.FontSize;
                if (!Double.IsNaN(text.LineHeight)) lines[text] = text.LineHeight;
            }
            Control control = node as Control;
            if (control != null) controls[control] = control.FontSize;
            Button button = node as Button;
            if (button != null && !Double.IsNaN(button.Height) && button.Height > 0)
                heights[button] = button.Height;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                DependencyObject dependent = child as DependencyObject;
                if (dependent != null) Collect(dependent);
            }
        }

        internal static double ReadWindowsTextScale()
        {
            try
            {
                // API pública de Windows Runtime, resuelta por reflexión para
                // no exigir al usuario un SDK o paquete WinRT para compilar.
                if (!winRtProbed)
                {
                    winRtProbed = true;
                    Type type = Type.GetType(
                        "Windows.UI.ViewManagement.UISettings, Windows, ContentType=WindowsRuntime", false);
                    if (type != null) { uiSettings = Activator.CreateInstance(type); uiScaleProperty = type.GetProperty("TextScaleFactor"); }
                }
                if (uiSettings != null && uiScaleProperty != null)
                {
                    double factor = Convert.ToDouble(uiScaleProperty.GetValue(uiSettings, null), CultureInfo.InvariantCulture);
                    if (factor >= 1.0 && factor <= 2.25) return factor;
                }
            }
            catch { /* La proyección WinRT no siempre está disponible en Framework 4.x. */ }
            try
            {
                // Compatibilidad: valor usado también por Windows Forms en
                // el código de Microsoft. Solo lectura, nunca se modifica.
                object stored = Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", 100);
                int value = Convert.ToInt32(stored, CultureInfo.InvariantCulture);
                if (value >= 100 && value <= 225) return value / 100.0;
            }
            catch { }
            return 1.0;
        }

        private static double TypeFactor(double baseSize, double factor)
        {
            // Los títulos tienen menor crecimiento relativo, conforme a la
            // recomendación de escala de texto del sistema.
            if (baseSize >= 32) return 1.0 + (factor - 1.0) * 0.43;
            if (baseSize >= 18) return 1.0 + (factor - 1.0) * 0.76;
            return factor;
        }

        internal bool Apply(double factor)
        {
            factor = Math.Max(1.0, Math.Min(2.25, factor));
            if (Math.Abs(applied - factor) < 0.005) return false;
            applied = factor;
            foreach (KeyValuePair<TextBlock, double> entry in labels)
                entry.Key.FontSize = entry.Value * TypeFactor(entry.Value, factor);
            foreach (KeyValuePair<Control, double> entry in controls)
                entry.Key.FontSize = entry.Value * TypeFactor(entry.Value, factor);
            foreach (KeyValuePair<TextBlock, double> entry in lines)
                entry.Key.LineHeight = entry.Value * TypeFactor(labels[entry.Key], factor);
            foreach (KeyValuePair<Button, double> entry in heights)
                entry.Key.Height = entry.Value * Math.Min(1.65, 1.0 + (factor - 1.0) * 0.48);
            return true;
        }
    }

    // Sin ventana por píxel-alpha: preserva el renderizado de texto WPF y
    // solicita el redondeo y la sombra gestionados por Windows 11.
    internal static class WindowAppearance
    {
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCACTIVATE = 0x0086;
        private const uint SWP_FRAME_FLAGS = 0x0037; // NOSIZE | NOMOVE | NOZORDER | NOACTIVATE | FRAMECHANGED
        private const double ResizeBorderDip = 7.0;

        private sealed class FrameState
        {
            internal bool SourceSubscribed;
            internal bool HookAdded;
        }

        private static readonly ConditionalWeakTable<Window, FrameState> States = new ConditionalWeakTable<Window, FrameState>();

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute,
            ref int preference, int size);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hwndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
        private static extern IntPtr DefWindowProcW(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        internal static void AttachFrame(Window window)
        {
            if (window == null || window.WindowStyle != WindowStyle.None) return;
            FrameState state = States.GetOrCreateValue(window);
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                if (!state.SourceSubscribed)
                {
                    state.SourceSubscribed = true;
                    window.SourceInitialized += delegate { AttachFrame(window); };
                }
                return;
            }

            if (state.HookAdded) return;
            HwndSource source = HwndSource.FromHwnd(hwnd);
            if (source == null) return;
            state.HookAdded = true;

            HwndSourceHook hook = (IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                FrameMessage(window, handle, message, wParam, lParam, ref handled);
            source.AddHook(hook);
            window.Closed += delegate { source.RemoveHook(hook); };
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_FRAME_FLAGS);
            RequestRoundedCorners(window);
        }

        private static IntPtr FrameMessage(Window window, IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WM_NCCALCSIZE)
            {
                handled = true;
                return IntPtr.Zero;
            }
            if (message == WM_NCACTIVATE && window.WindowState != WindowState.Minimized)
            {
                handled = true;
                return DefWindowProcW(hwnd, message, wParam, new IntPtr(-1));
            }
            if (message == WM_NCHITTEST && window.WindowState == WindowState.Normal && window.ResizeMode == ResizeMode.CanResize)
            {
                long packed = lParam.ToInt64();
                Point point;
                try
                {
                    point = window.PointFromScreen(new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF)));
                }
                catch (InvalidOperationException)
                {
                    return IntPtr.Zero;
                }

                bool left = point.X < ResizeBorderDip;
                bool right = point.X >= window.ActualWidth - ResizeBorderDip;
                bool top = point.Y < ResizeBorderDip;
                bool bottom = point.Y >= window.ActualHeight - ResizeBorderDip;
                int hit = top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 :
                          left ? 10 : right ? 11 : top ? 12 : bottom ? 15 : 0;
                if (hit != 0)
                {
                    handled = true;
                    return new IntPtr(hit);
                }
            }
            return IntPtr.Zero;
        }

        internal static void RequestRoundedCorners(Window window)
        {
            if (window == null) return;
            if (window.WindowStyle == WindowStyle.None)
                AttachFrame(window);
            try
            {
                int preference = window.WindowState == WindowState.Maximized ? 1 : 2;  // DWMWCP_DONOTROUND / DWMWCP_ROUND
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    // En Windows 10 el atributo 33 puede no existir: DWM
                    // devuelve error sin impedir la apertura de la ventana.
                    DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
                    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                    {
                        int caption = -1;
                        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
                    }
                }
                UpdateFrameTheme(window);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        internal static void UpdateFrameTheme(Window window)
        {
            if (window == null) return;
            try
            {
                int dark = ScoutTheme.Dark ? 1 : 0;
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd != IntPtr.Zero)
                    DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }

    // Un solo directorio por ejecución, con marcador y lista blanca estricta.
    // Ningún archivo del Scout instalado ni de Program Files se toca.
    internal sealed class AssetLifetime : IDisposable
    {
        private const string Prefix = "ScoutSetupFonts-";
        private const string MarkerName = ".scout-setup-fonts";
        private static readonly string[] Fonts = {
            "GoogleSans.ttf","GoogleSans-OFL.txt","Inter-Regular.ttf", "Inter-SemiBold.ttf", "Inter-Bold.ttf", "LICENSE.txt" };
        private string secret;
        private bool prepared;
        internal string Root { get; private set; }

        internal void Prepare()
        {
            string id = Guid.NewGuid().ToString("D");
            Root = Path.Combine(Path.GetTempPath(), Prefix + id);
            secret = "SCOUT_SETUP_FONTS::" + id;
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, MarkerName), secret, Encoding.UTF8);
            prepared = true;
            string fontDir = Path.Combine(Root, "Fonts");
            Directory.CreateDirectory(fontDir);
            foreach (string file in Fonts)
            {
                using (Stream input = Program.OpenResource(file))
                using (FileStream output = new FileStream(Path.Combine(fontDir, file),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
            }
        }

        internal FontFamily LoadScoutFont()
        {
            string folder=Path.Combine(Root,"Fonts")+Path.DirectorySeparatorChar;
            var font=new FontFamily(new Uri(folder,UriKind.Absolute),"./#Google Sans");
            var face=new Typeface(font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
            if(face.TryGetGlyphTypeface(out var glyph)&&glyph.FontUri.IsFile&&
                Path.GetFullPath(glyph.FontUri.LocalPath).StartsWith(folder,StringComparison.OrdinalIgnoreCase))return font;
            return LoadInter();
        }

        internal FontFamily LoadInter()
        {
            string directory = Path.Combine(Root, "Fonts") + Path.DirectorySeparatorChar;
            Uri location = new Uri(directory, UriKind.Absolute);
            FontFamily inter = new FontFamily(location, "./#Inter");
            GlyphTypeface glyph;
            Typeface regular = new Typeface(inter, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!regular.TryGetGlyphTypeface(out glyph) || glyph == null ||
                !Path.GetFullPath(glyph.FontUri.LocalPath).StartsWith(Path.GetFullPath(directory),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Inter no se cargó desde el paquete. Se canceló para no usar otra fuente silenciosamente.");
            }
            return inter;
        }

        internal void ValidateOwnership()
        {
            if (!prepared || String.IsNullOrEmpty(Root))
                throw new InvalidOperationException("Directorio temporal no inicializado.");
            string full = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar);
            string parent = Path.GetDirectoryName(full).TrimEnd(Path.DirectorySeparatorChar);
            string expected = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            string name = Path.GetFileName(full);
            Guid parsed;
            if (!parent.Equals(expected, StringComparison.OrdinalIgnoreCase) ||
                !name.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.Substring(Prefix.Length), "D", out parsed))
                throw new InvalidOperationException("Ruta temporal no reconocida.");
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("La carpeta temporal se convirtió en enlace.");
            string marker = Path.Combine(full, MarkerName);
            if (!File.Exists(marker) || File.ReadAllText(marker, Encoding.UTF8) != secret ||
                (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Marcador de propiedad ausente o inválido.");
        }

        public void Dispose()
        {
            if (!prepared) return;
            ValidateOwnership();
            string directory = Path.Combine(Root, "Fonts");
            if (Directory.Exists(directory))
            {
                if (Directory.GetDirectories(directory).Length != 0)
                    throw new InvalidOperationException("Subcarpeta de fuentes inesperada.");
                foreach (string file in Directory.GetFiles(directory))
                {
                    bool allowed = false;
                    foreach (string valid in Fonts)
                        if (Path.GetFileName(file).Equals(valid, StringComparison.OrdinalIgnoreCase)) allowed = true;
                    if (!allowed || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Recurso de fuente no reconocido: " + file);
                }
                foreach (string file in Fonts)
                {
                    string path = Path.Combine(directory, file);
                    if (File.Exists(path)) File.Delete(path);
                }
                Directory.Delete(directory, false);
            }
            if (Directory.GetDirectories(Root).Length != 0 || Directory.GetFiles(Root).Length != 1)
                throw new InvalidOperationException("Archivos ajenos detectados: no se elimina la carpeta.");
            File.Delete(Path.Combine(Root, MarkerName));
            Directory.Delete(Root, false);
            prepared = false;
        }
    }

    internal sealed class MascotMotion : IDisposable
    {
        private readonly ScaleTransform blink;
        private readonly TranslateTransform eyes;
        private readonly RotateTransform bodyRot;
        private readonly TranslateTransform bodyMove;
        private readonly DispatcherTimer idle;
        private readonly DispatcherTimer exploration;
        private readonly Random random = new Random();
        private bool searching;
        private bool disposed;
        private int installStage = -1;
        private int explorationIndex;

        // In the installer the shared MascotReaction (MascotPoseLayer) owns gaze, tilt,
        // body shift and exploration, as in the app; this class then only blinks.
        // Running both made every gesture fire twice and add up.
        private readonly bool blinkOnly;

        internal MascotMotion(ScaleTransform b, TranslateTransform e, RotateTransform r, TranslateTransform t, bool blinkOnly = false)
        {
            blink = b; eyes = e; bodyRot = r; bodyMove = t; this.blinkOnly = blinkOnly;
            blink.ScaleY = 1;
            idle = new DispatcherTimer();
            exploration = new DispatcherTimer();
            idle.Tick += delegate { if (!disposed) { Blink(); if (!blinkOnly && !searching && random.NextDouble() < .42) IdleGlance(); }
                idle.Interval = TimeSpan.FromMilliseconds(random.Next(2400, 5201)); };
            exploration.Interval = TimeSpan.FromMilliseconds(1570);
            exploration.Tick += delegate { if (searching) SemanticExplore(); };
        }

        internal void StartIdle()
        {
            if (disposed) return;
            idle.Interval = TimeSpan.FromMilliseconds(random.Next(2400, 5201));
            idle.Start();
        }
        internal void Blink() { if (!disposed) InstallerController.AnimateBlink(blink); }
        internal void SetSearching(bool yes)
        {
            if (disposed || searching == yes) return;
            searching = yes;
            exploration.Stop();
            installStage = -1;
            if (!yes && !blinkOnly) ResetGaze();
        }

        // Los gestos siguen el trabajo visible: la fase cambia solo al cruzar
        // un umbral, y la exploración mantiene un ciclo natural entre fases.
        internal void InstallProgress(int percent)
        {
            if (blinkOnly || !searching || disposed) return;
            int phase = percent < 22 ? 0 : percent < 74 ? 1 : percent < 92 ? 2 : 3;
            if (phase == installStage) return;
            installStage = phase;

            // Rigid body: only rotation, horizontal shift and gaze (approved blocks).
            if (phase == 0) // Preparación: observa la zona de progreso.
            {
                Blink();
                Gaze(8, 3, 280, 950);
            }
            else if (phase == 1) // Copia: exploración expresiva sostenida.
            {
                SemanticExplore();
                exploration.Start();
            }
            else if (phase == 2) // Verificación: inspecciona con intención.
            {
                exploration.Stop();
                Motion(eyes, TranslateTransform.XProperty, 180, -8, 510, 7, 950, 0);
                Motion(eyes, TranslateTransform.YProperty, 180, -2, 510, -4, 950, 0);
                Motion(bodyRot, RotateTransform.AngleProperty, 220, 1.5, 660, 0);
                Blink();
            }
            else // Limpieza: mirada breve y regreso al centro.
            {
                exploration.Stop();
                Gaze(0, 5, 250, 570);
            }
        }

        private void Motion(Animatable target, DependencyProperty property, params double[] timesAndValues)
        {
            // Pares milisegundo/valor; keyframes y easing, sin acumulación por frame.
            double now = (double)target.GetValue(property);
            target.BeginAnimation(property, null);
            target.SetValue(property, now);
            DoubleAnimationUsingKeyFrames frames = new DoubleAnimationUsingKeyFrames();
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(now,
                KeyTime.FromTimeSpan(TimeSpan.Zero)));
            for (int i = 0; i < timesAndValues.Length; i += 2)
            {
                EasingDoubleKeyFrame key = new EasingDoubleKeyFrame();
                key.KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(timesAndValues[i]));
                key.Value = timesAndValues[i + 1];
                key.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut };
                frames.KeyFrames.Add(key);
            }
            frames.Duration = new Duration(TimeSpan.FromMilliseconds(timesAndValues[timesAndValues.Length - 2]));
            frames.FillBehavior = FillBehavior.Stop;
            target.SetValue(property, timesAndValues[timesAndValues.Length - 1]);
            target.BeginAnimation(property, frames);
        }
        private void Gaze(double x, double y, int reach, int recover)
        {
            Motion(eyes, TranslateTransform.XProperty, reach, x, recover, 0);
            Motion(eyes, TranslateTransform.YProperty, reach, y, recover, 0);
        }
        internal void LookAtControls() { if (!blinkOnly && !searching) Gaze(10, 5, 310, 620); }
        private void IdleGlance()
        {
            double[][] poses = { new[] { -7.5, -3.0 }, new[] { 6.0, -4.0 },
                new[] { -5.5, 4.0 }, new[] { 7.0, 2.5 }, new[] { 0.0, -5.0 } };
            double[] pose = poses[random.Next(poses.Length)];
            Gaze(pose[0], pose[1], 290, 680);
        }
        internal void AttendChoice()
        {
            if (blinkOnly || searching) return;
            // Selección: 105 ms anticipación ocular; 235–440 ms atención, 680 ms retorno.
            Motion(eyes, TranslateTransform.XProperty, 105, 11, 440, 11, 680, 0);
            Motion(eyes, TranslateTransform.YProperty, 105, 5, 440, 5, 680, 0);
            Motion(bodyRot, RotateTransform.AngleProperty, 235, 2.1, 440, 2.1, 680, 0);
        }
        internal void CedeElPaso()
        {
            if (blinkOnly || searching) return;
            // Bloque 1 aprobado: B / ritmo natural (720 ms, 108/368/575 ms).
            Motion(eyes, TranslateTransform.XProperty, 108, 10, 575, 10, 720, 0);
            Motion(eyes, TranslateTransform.YProperty, 108, 3, 575, 3, 720, 0);
            Motion(bodyMove, TranslateTransform.XProperty, 368, -34, 575, -34, 720, 0);
            Motion(bodyRot, RotateTransform.AngleProperty, 368, -2.8, 575, -2.8, 720, 0);
        }
        internal void PermissionAttention()
        {
            // Denegar UAC NO es "sin resultados". Solo atención, sin gesto de negación.
            Blink(); Gaze(-7, 2, 230, 610);
        }
        private void SemanticExplore()
        {
            // Bloque 2 v1.1: ojo arriba/abajo/lados, revisitas; no usar puntos
            // de procesamiento salvo cuando exista un estado real que los amerite.
            double[][] paths = {
                new[] { -10.0, -7.0, 6.0, -3.0, -10.0, 4.0 },
                new[] { 9.0, -8.0, -5.0, 7.0, 9.0, -8.0 },
                new[] { -8.0, 6.0, 10.0, 2.0, -8.0, 6.0 },
                new[] { 5.0, 7.0, -9.0, -5.0, 5.0, 7.0 }
            };
            double[] seq = paths[explorationIndex++ % paths.Length];
            Motion(eyes, TranslateTransform.XProperty, 235, seq[0], 575, seq[2], 925, seq[4], 1350, 0);
            Motion(eyes, TranslateTransform.YProperty, 235, seq[1], 575, seq[3], 925, seq[5], 1350, 0);
        }
        private void ResetGaze()
        {
            Motion(eyes, TranslateTransform.XProperty, 180, 0);
            Motion(eyes, TranslateTransform.YProperty, 180, 0);
        }
        internal void Found()
        {
            if (blinkOnly) return;
            ResetGaze();
            Blink();
            Motion(bodyRot, RotateTransform.AngleProperty, 180, 1.4, 480, 0);
        }
        public void Dispose() { if (disposed) return; disposed = true; idle.Stop(); exploration.Stop(); }
    }
}
