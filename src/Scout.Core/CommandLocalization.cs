namespace Scout.Core;

/// <summary>Presentation only: stable IDs, original search labels and launch targets are unchanged.
/// Command texts are UiStrings carried by each <see cref="CommandSpec"/> (TitleText/DetailText).</summary>
public static class CommandLocalization
{
    public static string Title(CommandSpec command,string? language)
    {
        if(ScoutPreferenceCatalog.Find(command.Id) is {} preference)return ScoutLocalization.Text(preference.Title,language)+" · Scout";
        if(command.TitleText is {} title)return ScoutLocalization.Text(title,language);
        if(command.Id.StartsWith("volume-",StringComparison.Ordinal)&&int.TryParse(command.Id[7..],out int volume))return ScoutLocalization.Get(UiStrings.CommandVolumeAt,language,volume);
        if(command.Id.StartsWith("brightness-",StringComparison.Ordinal)&&int.TryParse(command.Id[11..],out int brightness))return ScoutLocalization.Get(UiStrings.CommandBrightnessAt,language,brightness);
        return command.Title;
    }
    public static string Category(CommandSpec command,string? language)=>CommandCategories.Display(command.Category,language);
    public static string Detail(CommandSpec command,string? language)
    {
        if(command.DetailText is {} detail)return ScoutLocalization.Text(detail,language);
        if(ScoutLocalization.NormalizeLanguage(language)!="en-US")return command.Detail;
        // Windows Settings pages without their own detail name their category and page.
        if(command.Id.StartsWith("win:",StringComparison.Ordinal))return ScoutLocalization.Get(UiStrings.CommandWinSettingsDetail,language,Category(command,language).Replace(CommandCategories.WindowsSettingsPrefix,""),Title(command,language));
        return command.Detail;
    }
    /// <summary>Confirmation question for a command that asks before running.</summary>
    public static string Confirmation(CommandSpec command,string? language)=>ScoutLocalization.NormalizeLanguage(language)=="en-US"
        ?ScoutLocalization.Get(UiStrings.CommandConfirm,language,Title(command,language),Detail(command,language))
        :ScoutLocalization.Get(UiStrings.CommandConfirm,language,command.Title,command.Detail);
}
