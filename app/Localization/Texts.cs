namespace XPost32Monitor.Localization;

public sealed record LanguageOption(string Code, string Name);

/// <summary>
/// UI strings. The original used .resx resources (en-US + pt-BR) and applied the culture
/// at startup, so a language change needs a restart; this keeps the same behaviour with
/// three plain dictionaries instead of generated resource classes.
/// </summary>
public sealed class Texts
{
    public static readonly LanguageOption[] Languages =
    [
        new("es-ES", "Español"),
        new("en-US", "English"),
        new("pt-BR", "Português (Brasil)"),
    ];

    private readonly IReadOnlyDictionary<string, string> _values;

    private Texts(IReadOnlyDictionary<string, string> values) => _values = values;

    public static Texts For(string? language) => language switch
    {
        "en-US" => new Texts(English),
        "pt-BR" => new Texts(Portuguese),
        _ => new Texts(Spanish),
    };

    private string T(string key) => _values.TryGetValue(key, out var value) ? value : key;

    public string AppTitle => T("AppTitle");
    public string Subtitle => T("Subtitle");
    public string Port => T("Port");
    public string RefreshPorts => T("RefreshPorts");
    public string RefreshPortsTip => T("RefreshPortsTip");
    public string Connect => T("Connect");
    public string Disconnect => T("Disconnect");
    public string ConsoleModel => T("ConsoleModel");
    public string Settings => T("Settings");
    public string Log => T("Log");
    public string Codes => T("Codes");
    public string SaveLog => T("SaveLog");
    public string ClearLog => T("ClearLog");
    public string AutoScroll => T("AutoScroll");
    public string CopyLog => T("CopyLog");
    public string Copied => T("Copied");
    public string Debug => T("Debug");
    public string Close => T("Close");
    public string Cancel => T("Cancel");
    public string Save => T("Save");
    public string Ok => T("Ok");
    public string Yes => T("Yes");
    public string No => T("No");

    public string StatusReady => T("StatusReady");
    public string StatusNoPorts => T("StatusNoPorts");
    public string StatusConnecting => T("StatusConnecting");
    public string StatusMonitoring => T("StatusMonitoring");
    public string StatusDisconnected => T("StatusDisconnected");
    public string StatusHandshakeFailed => T("StatusHandshakeFailed");
    public string StatusOldFirmware => T("StatusOldFirmware");
    public string StatusNoConfig => T("StatusNoConfig");
    public string StatusConnected => T("StatusConnected");
    public string StatusWriteError => T("StatusWriteError");

    public string Firmware => T("Firmware");
    public string Metadata => T("Metadata");
    public string AppVersion => T("AppVersion");
    public string Never => T("Never");
    public string NotConnected => T("NotConnected");

    public string Configuration => T("Configuration");
    public string Language => T("Language");
    public string Theme => T("Theme");
    public string ThemeDark => T("ThemeDark");
    public string ThemeLight => T("ThemeLight");
    public string ThemeSystem => T("ThemeSystem");
    public string Updates => T("Updates");
    public string CheckAppUpdates => T("CheckAppUpdates");
    public string CheckCodeUpdates => T("CheckCodeUpdates");
    public string CheckFwUpdates => T("CheckFwUpdates");
    public string CatalogUrl => T("CatalogUrl");
    public string LogSettings => T("LogSettings");
    public string ShowTimestamps => T("ShowTimestamps");
    public string DescriptionSettings => T("DescriptionSettings");
    public string ModeInline => T("ModeInline");
    public string ModeNewLine => T("ModeNewLine");
    public string ModeBottomPanel => T("ModeBottomPanel");
    public string RestartRequired => T("RestartRequired");
    public string LanguageChanged => T("LanguageChanged");
    public string UpdateCatalog => T("UpdateCatalog");
    public string MetadataUpdated => T("MetadataUpdated");
    public string MetadataUpToDate => T("MetadataUpToDate");

    public string Error => T("Error");
    public string Warning => T("Warning");
    public string NewMetadataTitle => T("NewMetadataTitle");
    public string NewMetadataText => T("NewMetadataText");
    public string MetadataUpdateFailed => T("MetadataUpdateFailed");
    public string MetadataLoadFailed => T("MetadataLoadFailed");
    public string LocalMetadataMissing => T("LocalMetadataMissing");
    public string NewAppRelease => T("NewAppRelease");
    public string NewFirmwareRelease => T("NewFirmwareRelease");
    public string OpenReleasePage => T("OpenReleasePage");
    public string InstalledVersion => T("InstalledVersion");
    public string LatestVersion => T("LatestVersion");
    public string Download => T("Download");
    public string SaveLogTitle => T("SaveLogTitle");
    public string LogFileType => T("LogFileType");
    public string SaveLogFailed => T("SaveLogFailed");
    public string ConnectionFailed => T("ConnectionFailed");
    public string NoPortSelected => T("NoPortSelected");
    public string InvalidCode => T("InvalidCode");
    public string DebugTools => T("DebugTools");
    public string FillDummyData => T("FillDummyData");
    public string Fill => T("Fill");
    public string DecodeStandalone => T("DecodeStandalone");
    public string Code => T("Code");
    public string Decode => T("Decode");
    public string Result => T("Result");
    public string Timestamp => T("Timestamp");

    public string VisitSite => T("VisitSite");
    public string Donate => T("Donate");

    private static readonly Dictionary<string, string> Spanish = new()
    {
        ["AppTitle"] = "XPost32 Monitor",
        ["Subtitle"] = "Monitor de códigos POST - Xbox One / Series",
        ["Port"] = "Puerto",
        ["RefreshPorts"] = "Refrescar",
        ["RefreshPortsTip"] = "Buscar puertos serie",
        ["Connect"] = "Conectar",
        ["Disconnect"] = "Desconectar",
        ["ConsoleModel"] = "Consola",
        ["Settings"] = "Ajustes",
        ["Log"] = "Registro",
        ["Codes"] = "códigos",
        ["SaveLog"] = "Guardar log",
        ["ClearLog"] = "Limpiar",
        ["AutoScroll"] = "Ir al final",
        ["CopyLog"] = "Copiar log",
        ["Copied"] = "Log copiado al portapapeles.",
        ["Debug"] = "Debug",
        ["Close"] = "Cerrar",
        ["Cancel"] = "Cancelar",
        ["Save"] = "Guardar",
        ["Ok"] = "Aceptar",
        ["Yes"] = "Sí",
        ["No"] = "No",
        ["StatusReady"] = "Elige un puerto y pulsa Conectar.",
        ["StatusNoPorts"] = "No hay puertos serie. Conecta la placa y refresca.",
        ["StatusConnecting"] = "Conectando...",
        ["StatusMonitoring"] = "Monitoreando códigos POST.",
        ["StatusDisconnected"] = "Desconectado. La placa sigue en marcha.",
        ["StatusHandshakeFailed"] = "La placa no respondió al CTRL+C. Comprueba el puerto.",
        ["StatusOldFirmware"] = "El firmware es anterior a v0.4.0; actualízalo para ver los códigos.",
        ["StatusNoConfig"] = "No se pudo leer la configuración del dispositivo.",
        ["StatusConnected"] = "Conectado.",
        ["StatusWriteError"] = "Error al escribir en el puerto.",
        ["Firmware"] = "Firmware",
        ["Metadata"] = "Catálogo",
        ["AppVersion"] = "App",
        ["Never"] = "nunca",
        ["NotConnected"] = "sin conectar",
        ["Configuration"] = "Configuración",
        ["Language"] = "Idioma",
        ["Theme"] = "Tema",
        ["ThemeDark"] = "Oscuro",
        ["ThemeLight"] = "Claro",
        ["ThemeSystem"] = "Sistema",
        ["Updates"] = "Actualizaciones",
        ["CheckAppUpdates"] = "Buscar nuevas versiones de la app",
        ["CheckCodeUpdates"] = "Actualizar el catálogo de códigos",
        ["CheckFwUpdates"] = "Avisar de nuevas versiones del firmware",
        ["CatalogUrl"] = "URL del catálogo",
        ["LogSettings"] = "Registro",
        ["ShowTimestamps"] = "Mostrar la hora en cada línea",
        ["DescriptionSettings"] = "Descripción del código",
        ["ModeInline"] = "En la misma línea",
        ["ModeNewLine"] = "En la línea siguiente",
        ["ModeBottomPanel"] = "En un panel inferior",
        ["RestartRequired"] = "Reinicio necesario",
        ["LanguageChanged"] = "El idioma se aplica al reiniciar la aplicación.",
        ["UpdateCatalog"] = "Actualizar catálogo",
        ["MetadataUpdated"] = "Catálogo actualizado.",
        ["MetadataUpToDate"] = "El catálogo ya está al día.",
        ["Error"] = "Error",
        ["Warning"] = "Aviso",
        ["NewMetadataTitle"] = "Catálogo nuevo",
        ["NewMetadataText"] = "Hay una actualización del catálogo de códigos. ¿Descargarla ahora?",
        ["MetadataUpdateFailed"] = "No se pudo actualizar el catálogo",
        ["MetadataLoadFailed"] = "No se pudo leer el catálogo local",
        ["LocalMetadataMissing"] = "Todavía no hay catálogo local. Conéctate a internet y actualízalo desde Ajustes.",
        ["NewAppRelease"] = "Hay una versión nueva de XPost32 Monitor.",
        ["NewFirmwareRelease"] = "Hay una versión nueva del firmware XPost32.",
        ["OpenReleasePage"] = "Abrir la página de descargas",
        ["InstalledVersion"] = "Instalada",
        ["LatestVersion"] = "Última publicada",
        ["Download"] = "Descargar",
        ["SaveLogTitle"] = "Guardar el log",
        ["LogFileType"] = "Fichero de log",
        ["SaveLogFailed"] = "No se pudo guardar el log",
        ["ConnectionFailed"] = "No se pudo conectar",
        ["NoPortSelected"] = "Elige un puerto primero.",
        ["InvalidCode"] = "Código no válido: {0}",
        ["DebugTools"] = "Herramientas de depuración",
        ["FillDummyData"] = "Rellenar con datos de prueba",
        ["Fill"] = "Rellenar",
        ["DecodeStandalone"] = "Decodificar un código suelto",
        ["Code"] = "Código",
        ["Decode"] = "Decodificar",
        ["Result"] = "Resultado",
        ["Timestamp"] = "Hora",
        ["VisitSite"] = "xboxresearch.com",
        ["Donate"] = "Invita a un café",
    };

    private static readonly Dictionary<string, string> English = new()
    {
        ["AppTitle"] = "XPost32 Monitor",
        ["Subtitle"] = "POST code monitor - Xbox One / Series",
        ["Port"] = "Port",
        ["RefreshPorts"] = "Refresh",
        ["RefreshPortsTip"] = "Scan for serial ports",
        ["Connect"] = "Connect",
        ["Disconnect"] = "Disconnect",
        ["ConsoleModel"] = "Console",
        ["Settings"] = "Settings",
        ["Log"] = "Log",
        ["Codes"] = "codes",
        ["SaveLog"] = "Save log",
        ["ClearLog"] = "Clear",
        ["AutoScroll"] = "Scroll to end",
        ["CopyLog"] = "Copy log",
        ["Copied"] = "Log copied to the clipboard.",
        ["Debug"] = "Debug",
        ["Close"] = "Close",
        ["Cancel"] = "Cancel",
        ["Save"] = "Save",
        ["Ok"] = "OK",
        ["Yes"] = "Yes",
        ["No"] = "No",
        ["StatusReady"] = "Pick a port and press Connect.",
        ["StatusNoPorts"] = "No serial ports found. Connect the board and refresh.",
        ["StatusConnecting"] = "Connecting...",
        ["StatusMonitoring"] = "Monitoring POST codes.",
        ["StatusDisconnected"] = "Disconnected. The board keeps running.",
        ["StatusHandshakeFailed"] = "The board did not answer CTRL+C. Check the port.",
        ["StatusOldFirmware"] = "Firmware is older than v0.4.0; update it to see codes.",
        ["StatusNoConfig"] = "Could not read the device configuration.",
        ["StatusConnected"] = "Connected.",
        ["StatusWriteError"] = "Error writing to the port.",
        ["Firmware"] = "Firmware",
        ["Metadata"] = "Catalogue",
        ["AppVersion"] = "App",
        ["Never"] = "never",
        ["NotConnected"] = "not connected",
        ["Configuration"] = "Configuration",
        ["Language"] = "Language",
        ["Theme"] = "Theme",
        ["ThemeDark"] = "Dark",
        ["ThemeLight"] = "Light",
        ["ThemeSystem"] = "System",
        ["Updates"] = "Updates",
        ["CheckAppUpdates"] = "Check for new app versions",
        ["CheckCodeUpdates"] = "Update the code catalogue",
        ["CheckFwUpdates"] = "Notify about new firmware versions",
        ["CatalogUrl"] = "Catalogue URL",
        ["LogSettings"] = "Log",
        ["ShowTimestamps"] = "Show the time on each line",
        ["DescriptionSettings"] = "Code description",
        ["ModeInline"] = "Same line",
        ["ModeNewLine"] = "Next line",
        ["ModeBottomPanel"] = "Bottom panel",
        ["RestartRequired"] = "Restart required",
        ["LanguageChanged"] = "The language is applied when the app restarts.",
        ["UpdateCatalog"] = "Update catalogue",
        ["MetadataUpdated"] = "Catalogue updated.",
        ["MetadataUpToDate"] = "The catalogue is already up to date.",
        ["Error"] = "Error",
        ["Warning"] = "Warning",
        ["NewMetadataTitle"] = "New catalogue",
        ["NewMetadataText"] = "A new code catalogue is available. Download it now?",
        ["MetadataUpdateFailed"] = "Could not update the catalogue",
        ["MetadataLoadFailed"] = "Could not read the local catalogue",
        ["LocalMetadataMissing"] = "There is no local catalogue yet. Go online and update it from Settings.",
        ["NewAppRelease"] = "A new version of XPost32 Monitor is available.",
        ["NewFirmwareRelease"] = "A new XPost32 firmware version is available.",
        ["OpenReleasePage"] = "Open the releases page",
        ["InstalledVersion"] = "Installed",
        ["LatestVersion"] = "Latest release",
        ["Download"] = "Download",
        ["SaveLogTitle"] = "Save the log",
        ["LogFileType"] = "Log file",
        ["SaveLogFailed"] = "Could not save the log",
        ["ConnectionFailed"] = "Could not connect",
        ["NoPortSelected"] = "Pick a port first.",
        ["InvalidCode"] = "Invalid code: {0}",
        ["DebugTools"] = "Debug tools",
        ["FillDummyData"] = "Fill with test data",
        ["Fill"] = "Fill",
        ["DecodeStandalone"] = "Decode a single code",
        ["Code"] = "Code",
        ["Decode"] = "Decode",
        ["Result"] = "Result",
        ["Timestamp"] = "Time",
        ["VisitSite"] = "xboxresearch.com",
        ["Donate"] = "Buy me a coffee",
    };

    private static readonly Dictionary<string, string> Portuguese = new()
    {
        ["AppTitle"] = "XPost32 Monitor",
        ["Subtitle"] = "Monitor de códigos POST - Xbox One / Series",
        ["Port"] = "Porta",
        ["RefreshPorts"] = "Atualizar",
        ["RefreshPortsTip"] = "Procurar portas seriais",
        ["Connect"] = "Conectar",
        ["Disconnect"] = "Desconectar",
        ["ConsoleModel"] = "Console",
        ["Settings"] = "Configurações",
        ["Log"] = "Registro",
        ["Codes"] = "códigos",
        ["SaveLog"] = "Salvar log",
        ["ClearLog"] = "Limpar",
        ["AutoScroll"] = "Ir para o fim",
        ["CopyLog"] = "Copiar log",
        ["Copied"] = "Log copiado para a área de transferência.",
        ["Debug"] = "Debug",
        ["Close"] = "Fechar",
        ["Cancel"] = "Cancelar",
        ["Save"] = "Salvar",
        ["Ok"] = "OK",
        ["Yes"] = "Sim",
        ["No"] = "Não",
        ["StatusReady"] = "Escolha uma porta e clique em Conectar.",
        ["StatusNoPorts"] = "Nenhuma porta serial. Conecte a placa e atualize.",
        ["StatusConnecting"] = "Conectando...",
        ["StatusMonitoring"] = "Monitorando códigos POST.",
        ["StatusDisconnected"] = "Desconectado. A placa continua funcionando.",
        ["StatusHandshakeFailed"] = "A placa não respondeu ao CTRL+C. Verifique a porta.",
        ["StatusOldFirmware"] = "O firmware é anterior a v0.4.0; atualize para ver os códigos.",
        ["StatusNoConfig"] = "Não foi possível ler a configuração do dispositivo.",
        ["StatusConnected"] = "Conectado.",
        ["StatusWriteError"] = "Erro ao escrever na porta.",
        ["Firmware"] = "Firmware",
        ["Metadata"] = "Catálogo",
        ["AppVersion"] = "App",
        ["Never"] = "nunca",
        ["NotConnected"] = "desconectado",
        ["Configuration"] = "Configuração",
        ["Language"] = "Idioma",
        ["Theme"] = "Tema",
        ["ThemeDark"] = "Escuro",
        ["ThemeLight"] = "Claro",
        ["ThemeSystem"] = "Sistema",
        ["Updates"] = "Atualizações",
        ["CheckAppUpdates"] = "Procurar novas versões do app",
        ["CheckCodeUpdates"] = "Atualizar o catálogo de códigos",
        ["CheckFwUpdates"] = "Avisar sobre novas versões do firmware",
        ["CatalogUrl"] = "URL do catálogo",
        ["LogSettings"] = "Registro",
        ["ShowTimestamps"] = "Mostrar a hora em cada linha",
        ["DescriptionSettings"] = "Descrição do código",
        ["ModeInline"] = "Na mesma linha",
        ["ModeNewLine"] = "Na linha seguinte",
        ["ModeBottomPanel"] = "Em um painel inferior",
        ["RestartRequired"] = "Reinício necessário",
        ["LanguageChanged"] = "O idioma é aplicado ao reiniciar o aplicativo.",
        ["UpdateCatalog"] = "Atualizar catálogo",
        ["MetadataUpdated"] = "Catálogo atualizado.",
        ["MetadataUpToDate"] = "O catálogo já está atualizado.",
        ["Error"] = "Erro",
        ["Warning"] = "Aviso",
        ["NewMetadataTitle"] = "Catálogo novo",
        ["NewMetadataText"] = "Há uma atualização do catálogo de códigos. Baixar agora?",
        ["MetadataUpdateFailed"] = "Não foi possível atualizar o catálogo",
        ["MetadataLoadFailed"] = "Não foi possível ler o catálogo local",
        ["LocalMetadataMissing"] = "Ainda não há catálogo local. Conecte-se à internet e atualize em Configurações.",
        ["NewAppRelease"] = "Há uma versão nova do XPost32 Monitor.",
        ["NewFirmwareRelease"] = "Há uma versão nova do firmware XPost32.",
        ["OpenReleasePage"] = "Abrir a página de downloads",
        ["InstalledVersion"] = "Instalada",
        ["LatestVersion"] = "Última publicada",
        ["Download"] = "Baixar",
        ["SaveLogTitle"] = "Salvar o log",
        ["LogFileType"] = "Arquivo de log",
        ["SaveLogFailed"] = "Não foi possível salvar o log",
        ["ConnectionFailed"] = "Não foi possível conectar",
        ["NoPortSelected"] = "Escolha uma porta primeiro.",
        ["InvalidCode"] = "Código inválido: {0}",
        ["DebugTools"] = "Ferramentas de depuração",
        ["FillDummyData"] = "Preencher com dados de teste",
        ["Fill"] = "Preencher",
        ["DecodeStandalone"] = "Decodificar um código isolado",
        ["Code"] = "Código",
        ["Decode"] = "Decodificar",
        ["Result"] = "Resultado",
        ["Timestamp"] = "Hora",
        ["VisitSite"] = "xboxresearch.com",
        ["Donate"] = "Pague um café",
    };
}
