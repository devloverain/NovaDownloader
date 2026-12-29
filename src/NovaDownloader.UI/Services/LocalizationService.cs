using System.Windows;

namespace NovaDownloader.UI.Services;

/// <summary>
/// Lightweight built-in localization supporting English, Persian (RTL), Arabic (RTL),
/// Spanish, German, French, Simplified Chinese, Turkish, Japanese, and Russian.
/// </summary>
public static class LocalizationService
{
    public static IReadOnlyList<(string Code, string DisplayName, bool IsRtl)> Languages { get; } =
    [
        ("en", "English", false),
        ("fa", "فارسی (Persian)", true),
        ("ar", "العربية (Arabic)", true),
        ("es", "Español (Spanish)", false),
        ("de", "Deutsch (German)", false),
        ("fr", "Français (French)", false),
        ("zh", "简体中文 (Chinese)", false),
        ("tr", "Türkçe (Turkish)", false),
        ("ja", "日本語 (Japanese)", false),
        ("ru", "Русский (Russian)", false)
    ];

    private static readonly Dictionary<string, Dictionary<string, string>> Strings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            ["AddUrl"] = "Add URL",
            ["Resume"] = "Resume",
            ["Stop"] = "Stop",
            ["StopAll"] = "Stop All",
            ["Delete"] = "Delete",
            ["Options"] = "Options",
            ["Scheduler"] = "Scheduler",
            ["Connected"] = "Connected"
        },
        ["fa"] = new()
        {
            ["AddUrl"] = "افزودن لینک",
            ["Resume"] = "ادامه",
            ["Stop"] = "توقف",
            ["StopAll"] = "توقف همه",
            ["Delete"] = "حذف",
            ["Options"] = "تنظیمات",
            ["Scheduler"] = "زمان‌بندی",
            ["Connected"] = "متصل"
        },
        ["ar"] = new()
        {
            ["AddUrl"] = "إضافة رابط",
            ["Resume"] = "استئناف",
            ["Stop"] = "إيقاف",
            ["StopAll"] = "إيقاف الكل",
            ["Delete"] = "حذف",
            ["Options"] = "الإعدادات",
            ["Scheduler"] = "الجدولة",
            ["Connected"] = "متصل"
        },
        ["es"] = new()
        {
            ["AddUrl"] = "Añadir URL",
            ["Resume"] = "Reanudar",
            ["Stop"] = "Detener",
            ["StopAll"] = "Detener todo",
            ["Delete"] = "Eliminar",
            ["Options"] = "Opciones",
            ["Scheduler"] = "Programador",
            ["Connected"] = "Conectado"
        },
        ["de"] = new()
        {
            ["AddUrl"] = "URL hinzufügen",
            ["Resume"] = "Fortsetzen",
            ["Stop"] = "Stopp",
            ["StopAll"] = "Alle stoppen",
            ["Delete"] = "Löschen",
            ["Options"] = "Optionen",
            ["Scheduler"] = "Zeitplaner",
            ["Connected"] = "Verbunden"
        },
        ["fr"] = new()
        {
            ["AddUrl"] = "Ajouter URL",
            ["Resume"] = "Reprendre",
            ["Stop"] = "Arrêter",
            ["StopAll"] = "Tout arrêter",
            ["Delete"] = "Supprimer",
            ["Options"] = "Options",
            ["Scheduler"] = "Planificateur",
            ["Connected"] = "Connecté"
        },
        ["zh"] = new()
        {
            ["AddUrl"] = "添加链接",
            ["Resume"] = "继续",
            ["Stop"] = "停止",
            ["StopAll"] = "全部停止",
            ["Delete"] = "删除",
            ["Options"] = "选项",
            ["Scheduler"] = "计划任务",
            ["Connected"] = "已连接"
        },
        ["tr"] = new()
        {
            ["AddUrl"] = "URL Ekle",
            ["Resume"] = "Sürdür",
            ["Stop"] = "Durdur",
            ["StopAll"] = "Tümünü Durdur",
            ["Delete"] = "Sil",
            ["Options"] = "Ayarlar",
            ["Scheduler"] = "Zamanlayıcı",
            ["Connected"] = "Bağlı"
        },
        ["ja"] = new()
        {
            ["AddUrl"] = "URLを追加",
            ["Resume"] = "再開",
            ["Stop"] = "停止",
            ["StopAll"] = "すべて停止",
            ["Delete"] = "削除",
            ["Options"] = "設定",
            ["Scheduler"] = "スケジューラー",
            ["Connected"] = "接続済み"
        },
        ["ru"] = new()
        {
            ["AddUrl"] = "Добавить URL",
            ["Resume"] = "Продолжить",
            ["Stop"] = "Стоп",
            ["StopAll"] = "Стоп всё",
            ["Delete"] = "Удалить",
            ["Options"] = "Настройки",
            ["Scheduler"] = "Планировщик",
            ["Connected"] = "Подключено"
        }
    };

    public static string Get(string key, string? langCode = null)
    {
        var code = langCode ?? UserSettingsService.Current.LanguageCode;
        if (Strings.TryGetValue(code, out var dict) && dict.TryGetValue(key, out var val))
            return val;
        return Strings["en"].TryGetValue(key, out var fallback) ? fallback : key;
    }

    public static void ApplyDirectionToWindow(Window window, string? langCode = null)
    {
        var code = langCode ?? UserSettingsService.Current.LanguageCode;
        var entry = Languages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
        window.FlowDirection = entry.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }
}
