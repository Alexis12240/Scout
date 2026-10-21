namespace Scout.Core;

public sealed record SettingsFocusSpec(string[] Ids,string[] Labels,string Role="any",SettingsNavigationStep[]? Navigation=null);
public sealed record SettingsNavigationStep(string[] Ids,string[] Labels);

/// <summary>Control identity is independent of the language used to search.
/// Windows resource descriptions supplement these fallback labels at runtime.</summary>
public static class SettingsFocusCatalog
{
    static readonly Dictionary<string,SettingsFocusSpec> specs=new(StringComparer.Ordinal)
    {
        ["network-properties"]=new(["SystemSettings_Network_Ethernet_IPAssignment","SystemSettings_Connections_IPAddress"],["IP assignment","Asignación de IP","Attribution IP","IP-Zuweisung","Atribuição de IP","Assegnazione IP"]),
        ["display-resolution"]=new(["SystemSettings_Display_Resolution"],["Display resolution","Resolución de pantalla","Résolution de l’écran","Bildschirmauflösung","Resolução da tela","Risoluzione dello schermo"],"combo"),
        ["display-brightness"]=new(["SystemSettings_Display_Brightness"],["Brightness","Brillo","Luminosité","Helligkeit","Brilho","Luminosità"],"slider"),
        ["display-scale"]=new(["SystemSettings_Display_Scaling"],["Scale","Escala","Mise à l’échelle","Skalierung","Ridimensionamento"],"combo"),
        ["wifi"]=new(["SystemSettings_Connections_WiFi_Enabled"],["Wi-Fi","WLAN"],"toggle"),
        ["wifi-random"]=new(["SystemSettings_Connections_Wifi_Randomization_Toggle"],["Random hardware addresses","Direcciones de hardware aleatorias","Adresses matérielles aléatoires","Zufällige Hardwareadressen","Endereços de hardware aleatórios","Indirizzi hardware casuali"],"toggle"),
        ["sound"]=new(["SystemSettings_Audio_Output_VolumeValue"],["Volume","Volumen","Lautstärke"],"slider"),
        ["sound-input"]=new(["SystemSettings_Audio_InputCollection"],["Input","Entrada","Entrée","Eingabe","Ingresso"]),
        ["sound-output"]=new(["SystemSettings_Audio_OutputCollection"],["Output","Salida","Sortie","Ausgabe","Saída","Uscita"]),
        ["colors"]=new(["SystemSettings_Personalize_Color_ColorMode"],["Choose your mode","Elige el modo","Choisir votre mode","Modus auswählen","Escolher seu modo","Scegli la modalità"],"combo")
    };
    public static SettingsFocusSpec NetworkProperties(bool wifi)=>wifi
        ?specs["network-properties"] with{Navigation=[new([], ["Hardware properties","Propiedades de hardware","Propriétés matérielles","Hardwareeigenschaften","Propriedades de hardware","Proprietà hardware"])]}
        :specs["network-properties"];
    public static SettingsFocusSpec? For(string action)=>specs.GetValueOrDefault(action.StartsWith("win:",StringComparison.Ordinal)?action[4..]:action);
}
