using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scout.Core;

namespace Scout.Glass;

/// <summary>
/// Interactive 4-step Liquid Glass guided setup wizard (<c>MaxWidth="520"</c>, <c>CornerRadius="16"</c>)
/// hosted inside <c>MainWindow</c>'s <c>InternalPageHost</c>, featuring <see cref="MascotView"/>.
/// </summary>
public partial class MascotWizardView : UserControl
{
    const int TotalSteps = 4;

    readonly WindowsSearchAdvisor windowsSearchAdvisor = new();
    readonly List<(string Id, CheckBox Toggle)> webWidgetCheckboxes = [];

    ScoutSettings settings = new();
    string language = "es-MX";
    int currentStep;
    bool isBinding;
    bool themeSubscribed;
    bool nextWindowsSearchActionDisables = true;

    IDisposable? reliefAttachment;
    IDisposable? shineAttachment;

    /// <summary>Raised when the user completes step 4 and clicks Finish.</summary>
    internal Action<bool>? ShortcutCapture;
    public event Action? Completed;

    /// <summary>Raised when the user clicks Skip or Close at any step.</summary>
    public event Action? Skipped;

    /// <summary>Raised when the user requests to launch the 3-sample "Hey Scout" voice enrollment view.</summary>
    public event Action? RequestVoiceEnrollment;

    /// <summary>Raised whenever a setting is modified inside the wizard so the host can persist and apply it.</summary>
    public event Action? SettingsChanged;

    /// <summary>Raised when the user explicitly clicks the opt-in Windows Search action button
    /// (<see langword="true"/> = disable <c>WSearch</c>, <see langword="false"/> = restore <c>WSearch</c>).</summary>
    public event Action<bool>? RequestWindowsSearchAction;

    public int CurrentStep => currentStep;

    public MascotWizardView()
    {
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        BuildDynamicSelectors();
        ApplyLocalization();
        UpdateStepVisuals(triggerMascot: false);
    }

    /// <summary>Binds the active <see cref="ScoutSettings"/> instance and language to the wizard.</summary>
    public void LoadSettings(ScoutSettings targetSettings, string? uiLanguage = null)
    {
        ArgumentNullException.ThrowIfNull(targetSettings);
        settings = targetSettings;
        language = ScoutLocalization.NormalizeLanguage(
            string.IsNullOrWhiteSpace(uiLanguage)
                ? (string.IsNullOrWhiteSpace(targetSettings.UILanguage) ? ScoutLocalization.CurrentLanguage : targetSettings.UILanguage)
                : uiLanguage);

        currentStep = 0;
        BuildDynamicSelectors();
        ApplyLocalization();
        SyncControlsFromSettings();
        RefreshWindowsSearchStatus();
        RefreshWakeProfileStatus();
        SetMascotColor(settings.BrandColor);
        UpdateStepVisuals(triggerMascot: IsLoaded);
    }

    /// <summary>Re-runs the read-only <see cref="WindowsSearchAdvisor.Inspect"/> check and updates Step 2.</summary>
    public void RefreshWindowsSearchStatus()
    {
        bool en = IsEnglish;
        WindowsSearchStatus status = windowsSearchAdvisor.Inspect();

        if (!status.ServiceInstalled || status.StartMode == WindowsSearchStartMode.NotInstalled)
        {
            WSearchStatusText.Text = en
                ? "Windows Search (WSearch) is not installed. No duplicate indexing detected."
                : "Windows Search (WSearch) no está instalado. No hay riesgo de indexación duplicada.";
            WSearchActionButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (status.CanOfferOptInDisable)
        {
            WSearchStatusText.Text = en
                ? "Windows Search (WSearch) is active and may index in parallel with Scout. You can optionally disable it (reversible, requires UAC)."
                : "Windows Search (WSearch) está activo y puede indexar en paralelo con Scout. Puedes desactivarlo opcionalmente (reversible, requiere UAC).";
            nextWindowsSearchActionDisables = true;
            WSearchActionButton.Content = en
                ? "Disable Windows Search (UAC)"
                : "Desactivar Windows Search (UAC)";
            WSearchActionButton.Visibility = Visibility.Visible;
        }
        else if (status.StartMode == WindowsSearchStartMode.Disabled)
        {
            WSearchStatusText.Text = en
                ? "Windows Search (WSearch) is disabled and stopped. Scout indexes without competing with WSearch."
                : "Windows Search (WSearch) está desactivado y detenido. Scout indexa sin competir con WSearch.";
            nextWindowsSearchActionDisables = false;
            WSearchActionButton.Content = en
                ? "Restore Windows Search (UAC)"
                : "Restaurar Windows Search (UAC)";
            WSearchActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            WSearchStatusText.Text = en
                ? "Windows Search (WSearch) is stopped and set to Manual. No automatic duplicate indexing risk."
                : "Windows Search (WSearch) está detenido en modo Manual. Sin riesgo automático de indexación duplicada.";
            WSearchActionButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Refreshes the "Hey Scout" wake-word enrollment indicator on Step 3.</summary>
    public void RefreshWakeProfileStatus()
    {
        bool en = IsEnglish;
        bool enrolled = !string.IsNullOrWhiteSpace(settings.WakeWordProfileJson);
        WakeProfileStatusText.Text = enrolled
            ? (en
                ? "Voice profile enrolled (3 samples). You can re-train at any time."
                : "Perfil de voz configurado (3 muestras). Puedes reentrenarlo cuando quieras.")
            : (en
                ? "Not trained yet. Raw audio is never stored."
                : "Sin entrenar todavía. Nunca se guarda audio crudo.");
    }

    /// <summary>Syncs the embedded <see cref="MascotView"/> with the active Scout brand color.</summary>
    public void SetMascotColor(string brandColor)
    {
        if (!string.IsNullOrWhiteSpace(brandColor))
            Mascot.SetColor(brandColor);
    }

    /// <summary>Refreshes Liquid Glass chrome brushes after a theme or High Contrast change.</summary>
    public void RefreshTheme()
    {
        CardBackdrop.Background = LiquidBrushes.CreatePanelTint();
        CardBackdrop.BorderBrush = LiquidBrushes.CreateGlassBorder();
        CardPolish.Background = LiquidBrushes.CreatePolish();
        UpdateStepPills();
    }

    bool IsEnglish => language == "en-US";

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!themeSubscribed)
        {
            ThemePalette.Changed += OnThemeChanged;
            themeSubscribed = true;
        }

        RefreshTheme();
        reliefAttachment ??= LiquidRelief.Attach(CardRelief, cornerRadius: 16.0, opacity: 0.70);
        shineAttachment ??= LiquidBrushes.AttachCursorShine(CardRoot, CardShine);
        RefreshWindowsSearchStatus();
        RefreshWakeProfileStatus();
        TriggerMascotForStep(currentStep);
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        reliefAttachment?.Dispose();
        reliefAttachment = null;
        shineAttachment?.Dispose();
        shineAttachment = null;

        if (themeSubscribed)
        {
            ThemePalette.Changed -= OnThemeChanged;
            themeSubscribed = false;
        }
    }

    void OnThemeChanged()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshTheme));
    }

    void BuildDynamicSelectors()
    {
        isBinding = true;
        try
        {
            bool en = IsEnglish;

            ThemeCombo.Items.Clear();
            ThemeCombo.Items.Add(new ComboBoxItem { Tag = ThemeModes.System, Content = en ? "System (automatic)" : "Sistema (automático)" });
            ThemeCombo.Items.Add(new ComboBoxItem { Tag = ThemeModes.Light, Content = en ? "Light" : "Claro" });
            ThemeCombo.Items.Add(new ComboBoxItem { Tag = ThemeModes.Dark, Content = en ? "Dark" : "Oscuro" });

            HotkeyCombo.Items.Clear();
            foreach (HotkeyPreset preset in Hotkeys.NonWindowsPresets)
            {
                HotkeyCombo.Items.Add(new ComboBoxItem
                {
                    Tag = preset,
                    Content = Hotkeys.Describe(preset.Modifiers, preset.Key, language)
                });
            }

            SpeechLanguageCombo.Items.Clear();
            SpeechLanguageCombo.Items.Add(new ComboBoxItem { Tag = "auto", Content = en ? "Automatic detection" : "Detección automática" });
            SpeechLanguageCombo.Items.Add(new ComboBoxItem { Tag = "es", Content = en ? "Spanish (es)" : "Español (es)" });
            SpeechLanguageCombo.Items.Add(new ComboBoxItem { Tag = "en", Content = en ? "English (en)" : "Inglés (en)" });

            WebWidgetsPanel.Children.Clear();
            webWidgetCheckboxes.Clear();
            foreach (WebWidgetDescriptor preset in WebWidgetCatalog.Presets)
            {
                var cb = new CheckBox
                {
                    Content = preset.Title,
                    Tag = preset.Id,
                    Margin = new Thickness(0, 3, 0, 5)
                };
                cb.Checked += OnWebWidgetToggled;
                cb.Unchecked += OnWebWidgetToggled;
                WebWidgetsPanel.Children.Add(cb);
                webWidgetCheckboxes.Add((preset.Id, cb));
            }
        }
        finally
        {
            isBinding = false;
        }
    }

    void SyncControlsFromSettings()
    {
        isBinding = true;
        try
        {
            SelectComboByTag(ThemeCombo, settings.ThemeMode, defaultIndex: 0);
            RefractionToggle.IsChecked = settings.LiquidRefraction;

            int hotkeyIndex = HotkeyCombo.Items.Count;
            HotkeyCombo.Items.Add(new ComboBoxItem{Content=UiText.Get(UiStrings.ChooseShortcut)});
            CustomShortcut.SetValue(settings.HotkeyModifiers,settings.HotkeyKey);
            CustomShortcut.Capturing=active=>ShortcutCapture?.Invoke(active);
            CustomShortcut.Changed=(mods,key)=>{
                settings.HotkeyModifiers=mods;
                settings.HotkeyKey=key;
                SettingsChanged?.Invoke();
                CustomShortcut.SetValue(settings.HotkeyModifiers,settings.HotkeyKey);
            };
            for (int i = 0; i < HotkeyCombo.Items.Count; i++)
            {
                if (HotkeyCombo.Items[i] is ComboBoxItem item && item.Tag is HotkeyPreset preset
                    && preset.Modifiers == settings.HotkeyModifiers && preset.Key == settings.HotkeyKey)
                {
                    hotkeyIndex = i;
                    break;
                }
            }
            if (HotkeyCombo.Items.Count > 0)
                HotkeyCombo.SelectedIndex = hotkeyIndex;
            CustomShortcut.Visibility=hotkeyIndex==HotkeyCombo.Items.Count-1?Visibility.Visible:Visibility.Collapsed;

            string speechLang = string.IsNullOrWhiteSpace(settings.SpeechLanguage) ? "auto" : settings.SpeechLanguage.Trim().ToLowerInvariant();
            SelectComboByTag(SpeechLanguageCombo, speechLang, defaultIndex: 0);
            SpeechEnhancerToggle.IsChecked = settings.SpeechEnhancerEnabled;
            WakeWordToggle.IsChecked = settings.WakeWordEnabled;

            var enabledSet = new HashSet<string>(settings.EnabledWebWidgets ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var (id, toggle) in webWidgetCheckboxes)
                toggle.IsChecked = enabledSet.Contains(id);
        }
        finally
        {
            isBinding = false;
        }
    }

    static void SelectComboByTag(ComboBox combo, string? tagValue, int defaultIndex)
    {
        if (combo.Items.Count == 0)
            return;

        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && item.Tag is string tag
                && string.Equals(tag, tagValue, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = Math.Clamp(defaultIndex, 0, combo.Items.Count - 1);
    }

    void ApplyLocalization()
    {
        bool en = IsEnglish;

        CloseButton.ToolTip = en ? "Skip" : "Omitir";
        SkipButton.Content = en ? "Skip" : "Omitir";
        BackButton.Content = en ? "Back" : "Anterior";

        ThemeLabel.Text = en ? "Visual theme" : "Tema visual";
        RefractionToggle.Content = en
            ? "Liquid Glass optical refraction (opt-in)"
            : "Refracción óptica Liquid Glass (opcional)";
        RefractionNoteText.Text = en
            ? "Off by default. When enabled, Scout locally captures the desktop backdrop behind the window for real-time refraction; no images ever leave your PC."
            : "Desactivada por defecto. Al activarla, Scout captura localmente el fondo detrás de la ventana para calcular la refracción óptica en tiempo real; ninguna imagen sale de tu equipo.";

        HotkeyLabel.Text = UiText.Get(UiStrings.SettingsShortcut);
        HotkeyHintText.Text = en
            ? "You can customize your shortcut anytime in Preferences."
            : "Puedes cambiar el atajo en cualquier momento desde Preferencias.";
        WSearchHeaderText.Text = en ? "Windows Search (WSearch) coexistence" : "Coexistencia con Windows Search (WSearch)";

        SpeechLanguageLabel.Text = en ? "Voice & dictation language" : "Idioma de dictado y voz";
        SpeechEnhancerToggle.Content = en
            ? "Local noise suppression (fast-dpdfnet)"
            : "Supresión de ruido local (fast-dpdfnet)";
        WakeWordToggle.Content = en
            ? "Enable \"Hey Scout\" wake word"
            : "Activar detección de voz «Hey Scout»";
        WakeProfileTitleText.Text = en ? "\"Hey Scout\" voice profile" : "Perfil de voz «Hey Scout»";
        EnrollVoiceButton.Content = en ? "Train (3 samples)" : "Entrenar (3 muestras)";

        MediaInfoTitleText.Text = en ? "Now Playing & quick sliders" : "Now Playing y controles rápidos";
        MediaInfoBodyText.Text = en
            ? "Control active media (SMTC), system volume, and screen brightness directly from Scout."
            : "Controla tu música activa (SMTC), volumen y brillo directamente desde la barra de Scout.";
        WebWidgetsLabel.Text = en ? "Optional Web Widgets (opt-in)" : "Widgets web opcionales (opt-in)";
        WebWidgetsHintText.Text = en
            ? "Automatically unloaded when idle to keep Scout lightweight."
            : "Se descargan automáticamente tras inactividad para mantener Scout ligero.";
    }

    void UpdateStepVisuals(bool triggerMascot)
    {
        bool en = IsEnglish;

        Step1Panel.Visibility = currentStep == 0 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = currentStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = currentStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = currentStep == 3 ? Visibility.Visible : Visibility.Collapsed;

        StepEyebrowText.Text = en
            ? $"STEP {currentStep + 1} OF {TotalSteps}"
            : $"PASO {currentStep + 1} DE {TotalSteps}";

        (StepTitleText.Text, StepSubtitleText.Text) = currentStep switch
        {
            0 => en
                ? ("Welcome to Scout", "Personalize appearance, shortcuts, voice, and widgets in under a minute.")
                : ("Bienvenido a Scout", "Personaliza apariencia, atajos, voz y widgets en menos de un minuto."),
            1 => en
                ? ("Activation & System", "Pick a comfortable global shortcut and review Windows Search coexistence.")
                : ("Activación y sistema", "Elige un atajo global cómodo y revisa la coexistencia con Windows Search."),
            2 => en
                ? ("Voice & \"Hey Scout\"", "Configure local dictation, noise suppression, and optional 3-sample wake word.")
                : ("Voz y «Hey Scout»", "Configura dictado local, supresión de ruido y activación por voz en 3 muestras."),
            _ => en
                ? ("Widgets & Ready", "Choose optional Web Widgets and start searching with Scout.")
                : ("Widgets y listo", "Elige widgets web opcionales y empieza a usar Scout.")
        };

        BackButton.IsEnabled = currentStep > 0;
        NextButton.Content = currentStep == TotalSteps - 1
            ? (en ? "Finish" : "Finalizar")
            : (en ? "Next" : "Siguiente");

        UpdateStepPills();

        if (triggerMascot)
            TriggerMascotForStep(currentStep);
    }

    void TriggerMascotForStep(int step)
    {
        switch (step)
        {
            case 0:
                Mascot.Greet();
                break;
            case 1:
                Mascot.Selection();
                break;
            case 2:
                Mascot.Typing(true);
                break;
            default:
                Mascot.Launch();
                break;
        }
    }

    void UpdateStepPills()
    {
        Border[] pills = [StepPill1, StepPill2, StepPill3, StepPill4];
        TextBlock[] labels = [StepPill1Text, StepPill2Text, StepPill3Text, StepPill4Text];

        for (int i = 0; i < pills.Length; i++)
        {
            bool completed = i < currentStep;
            bool active = i == currentStep;

            if (completed)
            {
                pills[i].SetResourceReference(Border.BackgroundProperty, "Accent");
                pills[i].SetResourceReference(Border.BorderBrushProperty, "Accent");
                labels[i].SetResourceReference(TextBlock.ForegroundProperty, "AccentInk");
            }
            else if (active)
            {
                pills[i].SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                pills[i].SetResourceReference(Border.BorderBrushProperty, "Accent");
                labels[i].SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            }
            else
            {
                pills[i].SetResourceReference(Border.BackgroundProperty, "RaisedBrush");
                pills[i].SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                labels[i].SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            }
        }
    }

    void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isBinding)
            return;
        if (ThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            settings.ThemeMode = mode;
            SettingsChanged?.Invoke();
        }
    }

    void OnRefractionChanged(object sender, RoutedEventArgs e)
    {
        if (isBinding)
            return;
        settings.LiquidRefraction = RefractionToggle.IsChecked == true;
        SettingsChanged?.Invoke();
    }

    void OnHotkeySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isBinding)
            return;
        if(HotkeyCombo.SelectedIndex==HotkeyCombo.Items.Count-1)
        {
            CustomShortcut.Visibility=Visibility.Visible;
            CustomShortcut.SetValue(settings.HotkeyModifiers,settings.HotkeyKey);
            Dispatcher.BeginInvoke(new Action(()=>{if(CustomShortcut.IsVisible)CustomShortcut.BeginCapture();}),System.Windows.Threading.DispatcherPriority.Input);
            return;
        }
        CustomShortcut.Visibility=Visibility.Collapsed;
        if (HotkeyCombo.SelectedItem is ComboBoxItem item && item.Tag is HotkeyPreset preset)
        {
            settings.HotkeyModifiers = preset.Modifiers;
            settings.HotkeyKey = preset.Key;
            SettingsChanged?.Invoke();
        }
    }

    void OnWSearchActionClick(object sender, RoutedEventArgs e)
    {
        RequestWindowsSearchAction?.Invoke(nextWindowsSearchActionDisables);
    }

    void OnSpeechLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isBinding)
            return;
        if (SpeechLanguageCombo.SelectedItem is ComboBoxItem item && item.Tag is string langCode)
        {
            settings.SpeechLanguage = langCode;
            SettingsChanged?.Invoke();
        }
    }

    void OnSpeechEnhancerChanged(object sender, RoutedEventArgs e)
    {
        if (isBinding)
            return;
        settings.SpeechEnhancerEnabled = SpeechEnhancerToggle.IsChecked == true;
        SettingsChanged?.Invoke();
    }

    void OnWakeWordChanged(object sender, RoutedEventArgs e)
    {
        if (isBinding)
            return;
        settings.WakeWordEnabled = WakeWordToggle.IsChecked == true;
        SettingsChanged?.Invoke();
    }

    void OnEnrollVoiceClick(object sender, RoutedEventArgs e)
    {
        RequestVoiceEnrollment?.Invoke();
    }

    void OnWebWidgetToggled(object sender, RoutedEventArgs e)
    {
        if (isBinding)
            return;

        settings.EnabledWebWidgets = webWidgetCheckboxes
            .Where(item => item.Toggle.IsChecked == true)
            .Select(item => item.Id)
            .ToList();
        SettingsChanged?.Invoke();
    }

    void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (currentStep <= 0)
            return;
        currentStep--;
        UpdateStepVisuals(triggerMascot: true);
    }

    void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (currentStep < TotalSteps - 1)
        {
            currentStep++;
            UpdateStepVisuals(triggerMascot: true);
            return;
        }

        settings.OnboardingCompleted = true;
        SettingsChanged?.Invoke();
        Mascot.Launch();
        Completed?.Invoke();
    }

    void OnSkipClick(object sender, RoutedEventArgs e)
    {
        settings.OnboardingCompleted = true;
        SettingsChanged?.Invoke();
        Skipped?.Invoke();
    }
}
