using Scout.Core;
namespace Scout;

/// <summary>What Scout promises, what it does with the user's things and what it is made with. The installer and the app say
/// the same. It has to describe what the code does: whoever changes where data goes or what is stored changes it here too.</summary>
internal static class LegalText
{
    internal readonly record struct Part(UiString Title, UiString Text);

    internal static readonly (UiString Name, Part[] Parts)[] Pages =
    [
        (UiStrings.LegalTerms,
        [
            new(UiStrings.LegalTermsWhat, UiStrings.LegalTermsWhatText),
            new(UiStrings.LegalTermsWarranty, UiStrings.LegalTermsWarrantyText),
            new(UiStrings.LegalTermsActions, UiStrings.LegalTermsActionsText),
            new(UiStrings.LegalTermsOthers, UiStrings.LegalTermsOthersText)
        ]),
        (UiStrings.LegalPrivacy,
        [
            new(UiStrings.LegalPrivacyLocal, UiStrings.LegalPrivacyLocalText),
            new(UiStrings.LegalPrivacyVoice, UiStrings.LegalPrivacyVoiceText),
            new(UiStrings.LegalPrivacyScreen, UiStrings.LegalPrivacyScreenText),
            new(UiStrings.LegalPrivacyInternet, UiStrings.LegalPrivacyInternetText),
            new(UiStrings.LegalPrivacyWeb, UiStrings.LegalPrivacyWebText),
            new(UiStrings.LegalPrivacyErase, UiStrings.LegalPrivacyEraseText)
        ]),
        (UiStrings.LegalLicenses,
        [
            new(UiStrings.LegalLicensesScout, UiStrings.LegalLicensesScoutText),
            new(UiStrings.LegalLicensesParts, UiStrings.LegalLicensesPartsText),
            new(UiStrings.LegalLicensesTools, UiStrings.LegalLicensesToolsText),
            new(UiStrings.LegalLicensesLook, UiStrings.LegalLicensesLookText),
            new(UiStrings.LegalLicensesModels, UiStrings.LegalLicensesModelsText)
        ])
    ];
    internal const int Terms = 0, Privacy = 1, Licenses = 2;
}
