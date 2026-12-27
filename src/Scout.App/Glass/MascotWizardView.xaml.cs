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

    /// <summary>Raised when another step is shown, counted from zero.</summary>
    internal event Action<int>? StepChanged;

    /// <summary>Raised whenever a setting is modified inside the wizard so the host can persist and apply it.</summary>
    public event Action? SettingsChanged;

    /// <summary>Raised when the user explicitly clicks the opt-in Windows Search action button
    /// (<see langword="true"/> = disable <c>WSearch</c>, <see langword="false"/> = restore <c>WSearch</c>).</summary>
    public event Action<bool>? RequestWindowsSearchAction;

    public int CurrentStep => currentStep;

    public MascotWizardView()
    {
        InitializeComponent();
        MaxWidth = 660 * TextScale.Row;
        CardRoot.MaxWidth = MaxWidth;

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
        WindowsSearchStatus status = windowsSearchAdvisor.Inspect();

        if (!status.ServiceInstalled || status.StartMode == WindowsSearchStartMode.NotInstalled)
        {
            WSearchStatusText.Text = T(UiStrings.WizardSearchAbsent);
            WSearchActionButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (status.CanOfferOptInDisable)
        {
            WSearchStatusText.Text = T(UiStrings.WizardSearchActive);
            nextWindowsSearchActionDisables = true;
            WSearchActionButton.Content = T(UiStrings.WizardSearchTurnOff);
            WSearchActionButton.Visibility = Visibility.Visible;
        }
        else if (status.StartMode == WindowsSearchStartMode.Disabled)
        {
            WSearchStatusText.Text = T(UiStrings.WizardSearchOff);
            nextWindowsSearchActionDisables = false;
            WSearchActionButton.Content = T(UiStrings.WizardSearchTurnOn);
            WSearchActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            WSearchStatusText.Text = T(UiStrings.WizardSearchManual);
            WSearchActionButton.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Refreshes the "Hey Scout" wake-word enrollment indicator on Step 3.</summary>
    public void RefreshWakeProfileStatus()
    {
        bool enrolled = !string.IsNullOrWhiteSpace(settings.WakeWordProfileJson);
        WakeProfileStatusText.Text = enrolled
            ? T(UiStrings.WizardVoiceKnown)
            : T(UiStrings.WizardVoiceUnknown);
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
            ThemeCombo.Items.Clear();
            ThemeCombo.Items.Add(new ComboBoxItem { Tag = ThemeModes.System, Content = T(UiStrings.WizardThemeSystem) });
            ThemeCombo.Items.Add(new ComboBoxItem { Tag = ThemeModes.Light, Content = T(UiStrings.WizardThemeLight) });
            ThemeCombo.Items.Add(new ComboBoxItem { Tag = ThemeModes.Dark, Content = T(UiStrings.WizardThemeDark) });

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
            SpeechLanguageCombo.Items.Add(new ComboBoxItem { Tag = "auto", Content = T(UiStrings.WizardLanguageAuto) });
            SpeechLanguageCombo.Items.Add(new ComboBoxItem { Tag = "es", Content = T(UiStrings.WizardLanguageSpanish) });
            SpeechLanguageCombo.Items.Add(new ComboBoxItem { Tag = "en", Content = T(UiStrings.WizardLanguageEnglish) });

            WebWidgetsPanel.Children.Clear();
            webWidgetCheckboxes.Clear();
            foreach (WebWidgetDescriptor preset in WebWidgetCatalog.Presets)
            {
                var cb = new CheckBox
                {
                    Content = preset.Title,
                    Tag = preset.Id,
                    Margin = new Thickness(0, 3, 32, 5)
                };
                cb.SetResourceReference(StyleProperty, "SettingsToggle");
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

    string T(UiString text) => ScoutLocalization.Text(text, language);

    void ApplyLocalization()
    {
        CloseButton.ToolTip = T(UiStrings.WizardSkip);
        SkipButton.Content = T(UiStrings.WizardSkip);
        BackButton.Content = T(UiStrings.WizardBack);

        ThemeLabel.Text = T(UiStrings.WizardThemeLabel);
        RefractionToggle.Content = T(UiStrings.WizardGlass);
        RefractionNoteText.Text = T(UiStrings.WizardGlassNote);

        HotkeyLabel.Text = UiText.Get(UiStrings.SettingsShortcut);
        HotkeyHintText.Text = T(UiStrings.WizardShortcutNote);
        WSearchHeaderText.Text = T(UiStrings.WizardSearchHeader);

        SpeechLanguageLabel.Text = T(UiStrings.WizardVoiceLanguage);
        SpeechEnhancerToggle.Content = T(UiStrings.WizardNoise);
        WakeWordToggle.Content = T(UiStrings.WizardWake);
        WakeProfileTitleText.Text = T(UiStrings.WizardWakeProfile);
        EnrollVoiceButton.Content = T(UiStrings.WizardWakeRecord);

        MediaInfoTitleText.Text = T(UiStrings.WizardMedia);
        MediaInfoBodyText.Text = T(UiStrings.WizardMediaNote);
        WebWidgetsLabel.Text = T(UiStrings.WizardWebWidgets);
        WebWidgetsHintText.Text = T(UiStrings.WizardWebWidgetsNote);
    }

    void UpdateStepVisuals(bool triggerMascot)
    {
        Step1Panel.Visibility = currentStep == 0 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = currentStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = currentStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = currentStep == 3 ? Visibility.Visible : Visibility.Collapsed;

        StepEyebrowText.Text = ScoutLocalization.Get(UiStrings.WizardStep, language, currentStep + 1, TotalSteps);

        (StepTitleText.Text, StepSubtitleText.Text) = currentStep switch
        {
            0 => (T(UiStrings.WizardTitleWelcome), T(UiStrings.WizardNoteWelcome)),
            1 => (T(UiStrings.WizardTitleOpen), T(UiStrings.WizardNoteOpen)),
            2 => (T(UiStrings.WizardTitleVoice), T(UiStrings.WizardNoteVoice)),
            _ => (T(UiStrings.WizardTitleReady), T(UiStrings.WizardNoteReady))
        };

        BackButton.IsEnabled = currentStep > 0;
        BackButton.Visibility = currentStep > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = currentStep == TotalSteps - 1
            ? T(UiStrings.WizardFinish)
            : T(UiStrings.WizardNext);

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
        Border[] dots = [StepPill1, StepPill2, StepPill3, StepPill4];
        for (int i = 0; i < dots.Length; i++)
        {
            dots[i].Width = i == currentStep ? 22 : 8;
            dots[i].Opacity = i == currentStep ? 0.95 : i < currentStep ? 0.6 : 0.3;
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

    /// <summary>Shows a step, counted from zero.</summary>
    internal void GoTo(int step)
    {
        currentStep = Math.Clamp(step, 0, TotalSteps - 1);
        UpdateStepVisuals(triggerMascot: IsLoaded);
        StepChanged?.Invoke(currentStep);
    }

    void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (currentStep <= 0)
            return;
        GoTo(currentStep - 1);
    }

    void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (currentStep < TotalSteps - 1)
        {
            GoTo(currentStep + 1);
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
