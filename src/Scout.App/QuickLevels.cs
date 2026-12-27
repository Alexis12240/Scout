using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using Scout.Core;
namespace Scout;

internal struct QuickLevelToggleState
{
    public const int DefaultRestorePercent = 50;

    public int LastNonZeroVolume { get; private set; }
    public int LastNonZeroBrightness { get; private set; }
    public bool IsDimmed { get; private set; }

    public int RestoreVolumePercent => LastNonZeroVolume > 0 ? LastNonZeroVolume : DefaultRestorePercent;
    public int RestoreBrightnessPercent => LastNonZeroBrightness > 0 ? LastNonZeroBrightness : DefaultRestorePercent;

    public void RecordObserved(HardwareLevelsSnapshot state)
    {
        if (state.VolumeAvailable && !state.IsMuted && state.VolumePercent > 0)
            LastNonZeroVolume = WidgetMath.ClampPercent(state.VolumePercent);
        if (state.BrightnessAvailable && state.BrightnessPercent > 0)
        {
            LastNonZeroBrightness = WidgetMath.ClampPercent(state.BrightnessPercent);
            IsDimmed = false;
        }
    }

    public void RecordUserLevel(bool brightnessMode, int value)
    {
        int clamped = WidgetMath.ClampPercent(value);
        if (brightnessMode)
        {
            if (clamped > 0)
            {
                LastNonZeroBrightness = clamped;
                IsDimmed = false;
            }
            else
            {
                IsDimmed = true;
            }
        }
        else if (clamped > 0)
        {
            LastNonZeroVolume = clamped;
        }
    }

    public (bool Mute, int? RestorePercent) ToggleVolume(int currentVolume, bool isMuted)
    {
        int clamped = WidgetMath.ClampPercent(currentVolume);
        if (isMuted || clamped <= 0)
            return (false, RestoreVolumePercent);

        LastNonZeroVolume = clamped;
        return (true, null);
    }

    public int ToggleBrightness(int currentBrightness)
    {
        int clamped = WidgetMath.ClampPercent(currentBrightness);
        if (clamped <= 0 || IsDimmed)
        {
            IsDimmed = false;
            return RestoreBrightnessPercent;
        }

        LastNonZeroBrightness = clamped;
        IsDimmed = true;
        return 0;
    }
}

public partial class MainWindow
{
    bool brightnessMode, paintingLevel, writingLevel;
    int? typedLevel;
    (bool brightness, int? value, bool? setMute)? pendingLevel;
    int levelRequest;
    QuickLevelToggleState levelToggleState;
    HardwareLevelsSnapshot lastPaintedLevels = HardwareLevelsSnapshot.Unavailable;
    bool EnglishLevels => UiText.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    string LevelName => brightnessMode ? (EnglishLevels ? "Brightness" : "Brillo") : (EnglishLevels ? "Volume" : "Volumen");

    void UpdateQuickLevel()
    {
        levelRequest++;
        typedLevel = null;
        var q = QueryBox.Text.Trim().ToLowerInvariant().TrimEnd('%').TrimEnd();
        var parts = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string term = parts.Length == 0 ? "" : parts[0];
        bool volume = term.Length >= 2 && ("volumen".StartsWith(term, StringComparison.Ordinal) || "volume".StartsWith(term, StringComparison.Ordinal));
        bool light = term.Length >= 2 && ("brillo".StartsWith(term, StringComparison.Ordinal) || "brightness".StartsWith(term, StringComparison.Ordinal));
        if (!volume && !light)
        {
            if (LevelPanel.Visibility != Visibility.Collapsed)
                LevelPanel.Visibility = Visibility.Collapsed;
            return;
        }
        bool wasVisible = LevelPanel.Visibility == Visibility.Visible;
        brightnessMode = light;
        if (parts.Length > 1)
        {
            int i = parts[1] is "al" or "a" or "to" ? 2 : 1;
            if (parts.Length == i + 1 && int.TryParse(parts[i], out var pct) && pct >= 0 && pct <= 100) typedLevel = pct;
        }
        LevelPanel.Visibility = Visibility.Visible;
        LevelIcon.Content = brightnessMode ? "\uE706" : "\uE767";
        AutomationProperties.SetName(LevelSlider, LevelName);
        var cached = hardwareSliderService?.CurrentLevels ?? HardwareLevelsSnapshot.Unavailable;
        PaintLevel(cached);
        if (hardwareSliderService is { } service)
            RefreshQuickLevel(service, levelRequest, brightnessMode, wasVisible ? 150 : 260).Observe("quick-level-read");
    }

    async Task RefreshQuickLevel(HardwareSliderService service, int request, bool includeBrightness, int delayMs)
    {
        await Task.Delay(delayMs);
        if (request != levelRequest || exiting || writingLevel) return;
        var snapshot = await service.RefreshAsync(includeBrightness);
        if (request != levelRequest || exiting || writingLevel) return;
        if (snapshot == lastPaintedLevels) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (request == levelRequest && !exiting && !writingLevel && LevelPanel.IsVisible && !LevelSlider.IsMouseCaptureWithin)
                PaintLevel(service.CurrentLevels);
        }, DispatcherPriority.Background);
    }

    void HardwareUpdated(HardwareLevelsSnapshot snapshot)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!exiting && !writingLevel && LevelPanel.IsVisible && !LevelSlider.IsMouseCaptureWithin)
                PaintLevel(hardwareSliderService?.CurrentLevels ?? snapshot);
        }));
    }

    void PaintLevel(HardwareLevelsSnapshot state)
    {
        lastPaintedLevels = state;
        levelToggleState.RecordObserved(state);
        bool available = brightnessMode ? state.BrightnessAvailable : state.VolumeAvailable;
        int rawValue = brightnessMode ? state.BrightnessPercent : state.VolumePercent;
        bool isMuted = !brightnessMode && state.IsMuted;
        bool isZeroOrMuted = brightnessMode ? (rawValue <= 0 || levelToggleState.IsDimmed) : (isMuted || rawValue <= 0);
        int displayValue = isMuted ? 0 : rawValue;
        paintingLevel = true;
        try
        {
            LevelSlider.IsEnabled = LevelIcon.IsEnabled = LevelPresets.IsEnabled = available;
            LevelSlider.Value = displayValue;
            LevelIcon.Opacity = available && isZeroOrMuted ? 0.55 : 1.0;
            LevelTitle.Text = LevelName + (isMuted ? (EnglishLevels ? " · Muted" : " · Silenciado") : "");
            LevelReadout.Text = available ? $"{displayValue} %" : "—";
            string iconAction = brightnessMode
                ? (isZeroOrMuted
                    ? (EnglishLevels ? $"Restore brightness to {levelToggleState.RestoreBrightnessPercent}%" : $"Restaurar brillo al {levelToggleState.RestoreBrightnessPercent} %")
                    : (EnglishLevels ? "Dim brightness to 0%" : "Brillo al 0 %"))
                : (isZeroOrMuted
                    ? (EnglishLevels ? $"Unmute and restore volume to {levelToggleState.RestoreVolumePercent}%" : $"Restaurar volumen al {levelToggleState.RestoreVolumePercent} %")
                    : (EnglishLevels ? "Mute volume" : "Silenciar volumen"));
            LevelIcon.ToolTip = iconAction;
            AutomationProperties.SetName(LevelIcon, iconAction);
            LevelHint.Text = !available ? (EnglishLevels ? "Unavailable on this device" : "No disponible en este dispositivo") :
                typedLevel is int n ? (EnglishLevels ? $"Enter to set {n}%" : $"Enter para aplicar {n} %") : "";
        }
        finally { paintingLevel = false; }
    }

    void LevelPreset_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, LevelIcon))
        {
            ToggleLevelIcon();
            return;
        }
        if (sender is Button b && int.TryParse(b.Tag as string, out int value)) QueueLevel(value);
    }

    void ToggleLevelIcon()
    {
        if (hardwareSliderService is null || !LevelIcon.IsEnabled || !LevelPanel.IsVisible) return;
        var current = hardwareSliderService.CurrentLevels;
        levelRequest++;
        if (brightnessMode)
        {
            int target = levelToggleState.ToggleBrightness(current.BrightnessPercent);
            pendingLevel = (true, target, null);
            ApplyOptimisticLevel(target, muted: false, dimmed: target <= 0);
        }
        else
        {
            var (mute, restorePercent) = levelToggleState.ToggleVolume(current.VolumePercent, current.IsMuted);
            if (mute)
            {
                pendingLevel = (false, null, true);
                ApplyOptimisticLevel(0, muted: true, dimmed: false);
            }
            else
            {
                int restore = restorePercent ?? QuickLevelToggleState.DefaultRestorePercent;
                pendingLevel = (false, restore, false);
                ApplyOptimisticLevel(restore, muted: false, dimmed: false);
            }
        }
        if (!writingLevel) WriteLevelAsync(hardwareSliderService).Observe("quick-level-write");
    }

    void ApplyOptimisticLevel(int displayValue, bool muted, bool dimmed)
    {
        paintingLevel = true;
        try
        {
            LevelSlider.Value = displayValue;
            LevelReadout.Text = $"{displayValue} %";
            LevelTitle.Text = LevelName + (muted ? (EnglishLevels ? " · Muted" : " · Silenciado") : "");
            LevelIcon.Opacity = (muted || dimmed || displayValue <= 0) ? 0.55 : 1.0;
        }
        finally { paintingLevel = false; }
    }

    void LevelSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!paintingLevel && IsLoaded && LevelPanel.IsVisible && LevelSlider.IsEnabled) QueueLevel((int)Math.Round(e.NewValue));
    }

    void QueueLevel(int value)
    {
        if (hardwareSliderService is null || !LevelSlider.IsEnabled || !LevelPanel.IsVisible) return;
        int clamped = WidgetMath.ClampPercent(value);
        levelToggleState.RecordUserLevel(brightnessMode, clamped);
        bool? setMute = !brightnessMode && clamped > 0 ? false : null;
        pendingLevel = (brightnessMode, clamped, setMute);
        levelRequest++;
        LevelReadout.Text = $"{clamped} %";
        LevelIcon.Opacity = clamped <= 0 ? 0.55 : 1.0;
        if (!brightnessMode && clamped > 0) LevelTitle.Text = LevelName;
        if (!writingLevel) WriteLevelAsync(hardwareSliderService).Observe("quick-level-write");
    }

    async Task WriteLevelAsync(HardwareSliderService service)
    {
        writingLevel = true;
        try
        {
            while (pendingLevel != null && !exiting)
            {
                await Task.Delay(55);
                if (exiting || pendingLevel is not { } target) break;
                pendingLevel = null;
                bool ok;
                if (target.brightness)
                {
                    ok = await service.TrySetBrightnessPercentAsync(target.value ?? 0);
                }
                else if (target.setMute is bool muteFlag && target.value is int volPercent)
                {
                    ok = await service.TrySetVolumeAndMuteAsync(volPercent, muteFlag);
                }
                else if (target.setMute is bool onlyMute)
                {
                    ok = await service.TrySetMutedAsync(onlyMute);
                }
                else
                {
                    ok = await service.TrySetVolumePercentAsync(target.value ?? 0);
                }
                if (!ok && target.brightness == brightnessMode)
                {
                    // Only the last level asked for is worth trying again.
                    Action? retry = pendingLevel is null ? () =>
                    {
                        pendingLevel = target;
                        if (!writingLevel) WriteLevelAsync(service).Observe("quick-level-write");
                    } : null;
                    NotifyFailure(EnglishLevels ? "Could not change the level" : "No se pudo cambiar el nivel", retry);
                }
            }
        }
        finally
        {
            writingLevel = false;
            if (!exiting && LevelPanel.IsVisible) PaintLevel(service.CurrentLevels);
        }
    }
}


