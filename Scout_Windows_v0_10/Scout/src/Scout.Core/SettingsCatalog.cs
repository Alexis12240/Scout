namespace Scout.Core;
public static class SettingsCatalog
{
    public sealed record Entry(string Id,string Title,string Category,string Uri,string Aliases,int MinBuild=0);
    public static readonly Entry[] All=[
        new("visual","Efectos de transparencia y animaciones","Accesibilidad","easeofaccess-visualeffects","transparencia transparency acrylic mica efectos visuales animations"),
        new("taskbar","Barra de tareas","Personalización","taskbar","taskbar bandeja iconos alineacion"),
        new("colors","Colores y modo oscuro","Personalización","colors","colors dark light tema acento"),
        new("background","Fondo de escritorio","Personalización","personalization-background","wallpaper background fondo"),
        new("themes","Temas de Windows","Personalización","themes","themes apariencia"),
        new("start","Menú Inicio","Personalización","personalization-start","start menu inicio"),
        new("lockscreen","Pantalla de bloqueo","Personalización","lockscreen","lock screen fondo bloqueo"),
        new("fonts","Fuentes y tipografías","Personalización","fonts","fonts tipografia letras"),
        new("display","Pantalla, escala y resolución","Sistema","display","display monitor resolucion escala"),
        new("sound","Sonido y dispositivos de audio","Sistema","sound","sound altavoz speaker volumen salida entrada"),
        new("notifications","Notificaciones","Sistema","notifications","notifications alertas"),
        new("power","Energía y batería","Sistema","powersleep","power sleep bateria suspension"),
        new("storage","Almacenamiento","Sistema","storagesense","storage disco espacio limpieza"),
        new("multitasking","Multitarea y ajuste de ventanas","Sistema","multitasking","snap multitasking ventanas escritorios"),
        new("about","Acerca de este equipo","Sistema","about","about especificaciones ram procesador version windows"),
        new("wifi","Wi-Fi","Red","network-wifi","wifi wireless inalambrica"),
        new("ethernet","Ethernet","Red","network-ethernet","ethernet cable lan"),
        new("vpn","VPN","Red","network-vpn","vpn"),
        new("proxy","Proxy","Red","network-proxy","proxy"),
        new("hotspot","Zona con cobertura inalámbrica móvil","Red","network-mobilehotspot","hotspot compartir internet"),
        new("bluetooth","Bluetooth y dispositivos","Dispositivos","bluetooth","bluetooth pairing emparejar"),
        new("printers","Impresoras y escáneres","Dispositivos","printers","printer impresora scanner"),
        new("mouse","Mouse y puntero","Dispositivos","mousetouchpad","mouse raton velocidad puntero"),
        new("touchpad","Panel táctil","Dispositivos","devices-touchpad","touchpad gestos"),
        new("usb","Dispositivos USB","Dispositivos","usb","usb"),
        new("apps","Aplicaciones instaladas","Aplicaciones","appsfeatures","installed apps uninstall desinstalar programas"),
        new("defaultapps","Aplicaciones predeterminadas","Aplicaciones","defaultapps","default apps navegador predeterminado"),
        new("startup","Aplicaciones de inicio","Aplicaciones","startupapps","startup apps arranque iniciar windows"),
        new("accounts","Tu cuenta","Cuentas","yourinfo","account cuenta usuario"),
        new("signin","Opciones de inicio de sesión","Cuentas","signinoptions","password pin hello contrasena inicio sesion"),
        new("users","Otros usuarios","Cuentas","otherusers","users usuarios familia"),
        new("date","Fecha y hora","Idioma y hora","dateandtime","time date reloj fecha zona horaria"),
        new("language","Idioma y región","Idioma y hora","regionlanguage","language region idioma teclado"),
        new("microphone","Privacidad del micrófono","Privacidad","privacy-microphone","microphone microfono permisos"),
        new("camera","Privacidad de la cámara","Privacidad","privacy-webcam","camera webcam camara permisos"),
        new("location","Ubicación y permisos","Privacidad","privacy-location","location gps ubicacion"),
        new("security","Seguridad de Windows","Seguridad","windowsdefender","security defender antivirus firewall"),
        new("update","Windows Update","Actualizaciones","windowsupdate","update actualizaciones actualizar windows"),
        new("recovery","Recuperación de Windows","Sistema","recovery","recovery restaurar recuperar restablecer"),
        new("textsize","Tamaño del texto","Accesibilidad","easeofaccess-display","text size texto letras tamano"),
        new("magnifier","Lupa","Accesibilidad","easeofaccess-magnifier","magnifier zoom lupa"),
        new("contrast","Temas de contraste","Accesibilidad","easeofaccess-highcontrast","contrast alto contraste"),
        new("keyboard","Teclado y accesibilidad","Accesibilidad","easeofaccess-keyboard","keyboard teclado teclas especiales"),
        new("captions","Subtítulos","Accesibilidad","easeofaccess-closedcaptioning","captions subtitles subtitulos"),
        new("gaming","Modo Juego","Juegos","gaming-gamemode","gaming game mode juegos"),
        new("clipboard","Configuración del portapapeles","Sistema","clipboard","clipboard historial portapapeles")
    ];
    public static IEnumerable<CommandSpec> Commands=>All.Select(e=>new CommandSpec("win:"+e.Id,e.Title,"Windows · "+e.Category,"\uE713","Abrir esta página de Configuración de Windows.",e.Aliases+" windows settings configuracion de windows ajustes de windows"));
    public static bool IsCategoryQuery(string query)=>Ranking.Normalize(query.Trim()) is "windows settings" or "settings windows" or "configuracion de windows" or "ajustes de windows";
    public static string Target(string id)=>"ms-settings:"+All.Single(e=>"win:"+e.Id==id).Uri;
}
