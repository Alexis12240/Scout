// Visual components from the supplied native Scout Setup design.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    /// <summary>Installer and uninstaller are always dark, also with Windows in light. Only high contrast changes their
    /// colours, and then every one comes from Windows.</summary>
    internal static class ScoutTheme
    {
        private static bool applied, appliedContrast;

        internal static bool RefreshFromWindows()
        {
            bool contrast = SystemParameters.HighContrast;
            if (applied && contrast == appliedContrast) return false;
            applied = true;
            appliedContrast = contrast;

            Brush window = SystemColors.WindowBrush, text = SystemColors.WindowTextBrush, off = SystemColors.GrayTextBrush;
            Brush button = SystemColors.ControlBrush, chosen = SystemColors.HighlightBrush, clear = Brushes.Transparent;
            void Set(string key, Brush normal, Brush system) => Application.Current.Resources[key] = contrast ? system : normal;

            Set("BaseBrush", Brushes.Black, window);
            Set("TitleBrush", White(0.98), text);
            Set("TextBrush", White(0.92), text);
            Set("BodyBrush", White(0.78), text);
            Set("DetailBrush", White(0.72), text);
            Set("ButtonText", White(0.98), SystemColors.ControlTextBrush);
            Set("OffText", White(0.45), off);
            Set("NeutralFill", White(0.13), button);
            Set("NeutralHover", White(0.19), button);
            Set("NeutralPressed", White(0.25), button);
            Set("NeutralOff", White(0.07), button);
            Set("QuietHover", White(0.10), button);
            Set("QuietPressed", White(0.16), button);
            Set("PrimaryOff", White(0.10), button);
            Set("Lighten", White(0.12), clear);
            Set("Darken", Tone(Colors.Black, 0.12), clear);
            Set("DangerFill", Tone(Color.FromRgb(0xBE, 0x18, 0x14), 0.40), chosen);
            Set("DangerText", Tone(Color.FromRgb(0xFF, 0xB3, 0xAB), 1), SystemColors.HighlightTextBrush);
            Set("DangerHover", White(0.05), clear);
            Set("DangerPressed", White(0.10), clear);
            Set("CardFill", White(0.08), window);
            Set("CardHover", White(0.12), window);
            Set("CardChosen", White(0.16), window);
            Set("CardLine", White(0.10), text);
            Set("PanelFill", Tone(Color.FromRgb(0x1C, 0x1C, 0x22), 1), window);
            Set("Scrim", Tone(Colors.Black, 0.55), Tone(Colors.Black, 0.55));
            Set("SwitchOff", White(0.25), button);
            Set("SwitchThumb", Brushes.White, text);
            Set("FocusLine", White(0.92), text);
            Set("EdgeBrush", clear, text);
            Set("ChoiceLine", White(0.45), text);
            Set("WarningIcon", Tone(Color.FromRgb(0xFF, 0xC0, 0x5A), 1), text);
            Set("ErrorIcon", Tone(Color.FromRgb(0xFF, 0x8C, 0x84), 1), text);
            return true;
        }

        private static Brush White(double opacity) => Tone(Colors.White, opacity);

        private static Brush Tone(Color color, double opacity)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * opacity), color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>The colour the person chose, on everything that wears it: main button, switches, ring, mascot and the floor
    /// of light at the bottom of the window.</summary>
    internal sealed class SetupPalette
    {
        internal const string Default = "Violet";
        internal sealed record Tones(string Name, Color Accent, Color Floor, Color[] Body);

        private static readonly Dictionary<string, Tones> Known = new Tones[]
        {
            new("Violet", Rgb(0xB98AFF), Rgb(0x5A2DB4), new[] { Rgb(0xCF9FFF), Rgb(0xA768F3), Rgb(0x7439D0) }),
            new("Cyan", Rgb(0x46D9EE), Rgb(0x0B6273), new[] { Rgb(0x91F1F9), Rgb(0x4AD9ED), Rgb(0x18AFC6) }),
            new("Coral", Rgb(0xFF887E), Rgb(0x93394B), new[] { Rgb(0xFFB9A8), Rgb(0xFF857E), Rgb(0xD95776) }),
            new("Amber", Rgb(0xFFC05A), Rgb(0x7D5210), new[] { Rgb(0xFFE4A2), Rgb(0xFFC25D), Rgb(0xECA240) })
        }.ToDictionary(t => t.Name);

        private static readonly Color Unlit = Rgb(0x23232B), OnAccent = Rgb(0x14141B);
        private static readonly (double Alpha, double Offset)[] FloorStops =
            { (0, 0.40), (24, 0.55), (54, 0.64), (92, 0.73), (139, 0.82), (194, 0.91), (255, 1.00) };
        private static readonly (double Alpha, double Offset)[] PoolStops =
            { (255, 0), (184, 0.15), (125, 0.30), (77, 0.45), (41, 0.60), (10, 0.80), (0, 1) };

        private static readonly double[] BodyStops = { 0, 0.43, 1 };
        private static readonly TimeSpan Change = TimeSpan.FromMilliseconds(240);

        private readonly ResourceDictionary resources;
        private Tones tones = Known[Default];
        private bool lit = true;
        // Accent, floor and the three tones of the mascot: what is on screen now and where it is going.
        private Color[] shown, from;
        private DispatcherTimer clock;
        private readonly Stopwatch elapsed = new Stopwatch();

        internal string Name => tones.Name;
        internal static bool Contains(string name) => name != null && Known.ContainsKey(name);
        internal static IEnumerable<Tones> All => Known.Values;

        internal SetupPalette(ResourceDictionary resources)
        {
            this.resources = resources;
            Refresh();
        }

        internal void Choose(string name, bool animate)
        {
            if (!Contains(name)) return;
            tones = Known[name];
            Paint(animate);
        }

        /// <summary>Without light the floor is grey: something did not finish. The mascot keeps its colour.</summary>
        internal void Light(bool on, bool animate)
        {
            if (lit == on) return;
            lit = on;
            Paint(animate);
        }

        /// <summary>Call again when Windows enters or leaves high contrast.</summary>
        internal void Refresh()
        {
            resources["AccentText"] = SystemParameters.HighContrast ? SystemColors.HighlightTextBrush : Frozen(new SolidColorBrush(OnAccent));
            Paint(false);
        }

        private Color[] Target => new[] { tones.Accent, lit ? tones.Floor : Unlit, tones.Body[0], tones.Body[1], tones.Body[2] };

        // WPF freezes a brush as soon as a style takes it from the resources, so a change of colour
        // puts new brushes instead of animating the ones in use.
        private void Paint(bool animate)
        {
            clock?.Stop();
            if (!animate || shown == null || !SystemParameters.ClientAreaAnimation) { Put(Target); return; }
            from = shown;
            elapsed.Restart();
            if (clock == null)
            {
                clock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                clock.Tick += (sender, args) => Step();
            }
            clock.Start();
        }

        private void Step()
        {
            double share = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / Change.TotalMilliseconds);
            Color[] target = Target;
            if (share >= 1) clock.Stop();
            Put(share >= 1 ? target : target.Select((color, i) => Mix(from[i], color, share)).ToArray());
        }

        private void Put(Color[] colors)
        {
            shown = colors;
            bool contrast = SystemParameters.HighContrast;
            resources["Accent"] = contrast ? SystemColors.HighlightBrush : Frozen(new SolidColorBrush(colors[0]));
            resources["FloorBrush"] = contrast ? Brushes.Transparent
                : Frozen(new LinearGradientBrush(Stops(FloorStops, colors[1]), new Point(0, 0), new Point(0, 1)));
            resources["PoolBrush"] = contrast ? Brushes.Transparent : Frozen(new RadialGradientBrush(Stops(PoolStops, colors[0])));
            resources["MascotBrush"] = Frozen(new LinearGradientBrush(
                new GradientStopCollection(BodyStops.Select((offset, i) => new GradientStop(colors[2 + i], offset))), new Point(0, 0), new Point(1, 1)));
        }

        private static GradientStopCollection Stops((double Alpha, double Offset)[] stops, Color color) =>
            new GradientStopCollection(stops.Select(stop => new GradientStop(WithAlpha(color, stop.Alpha), stop.Offset)));

        private static Color Mix(Color a, Color b, double share) => Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * share), (byte)Math.Round(a.G + (b.G - a.G) * share), (byte)Math.Round(a.B + (b.B - a.B) * share));

        private static Brush Frozen(Brush brush) { brush.Freeze(); return brush; }

        private static Color WithAlpha(Color color, double alpha) => Color.FromArgb((byte)alpha, color.R, color.G, color.B);
        private static Color Rgb(int value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    /// <summary>A border whose ends are always half circles, also when the Windows text size makes it taller.</summary>
    /// <remarks>A medium button inside a card is a rectangle: its style gives a smaller share of the height.</remarks>
    public sealed class Capsule : Border
    {
        public static readonly DependencyProperty ShareProperty = DependencyProperty.RegisterAttached("Share", typeof(double), typeof(Capsule),
            new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.Inherits));
        public static double GetShare(DependencyObject piece) => (double)piece.GetValue(ShareProperty);
        public static void SetShare(DependencyObject piece, double share) => piece.SetValue(ShareProperty, share);

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            CornerRadius = new CornerRadius(info.NewSize.Height * GetShare(this));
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

        /// <summary>Changes the size a text has at 100 %, keeping what the person asked Windows for.</summary>
        internal void Resize(TextBlock text, double size)
        {
            labels[text] = size;
            text.FontSize = size * TypeFactor(size, Math.Max(1, applied));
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
                int dark = 1;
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
