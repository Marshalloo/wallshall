using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

class AppSettings
{
    public static readonly string AppDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wallshall");
    public static string DefaultCacheDir => Path.Combine(AppDir, "cache");
    public static string DefaultFavoritesDir => Path.Combine(AppDir, "favorites");
    static readonly string FilePath = Path.Combine(AppDir, "settings.json");

    public string ApiKeyProtected { get; set; } = "";

    [JsonIgnore]
    public string ApiKey
    {
        get => Unprotect(ApiKeyProtected);
        set => ApiKeyProtected = Protect(value.Trim());
    }

    public bool General { get; set; } = true;
    public bool Anime { get; set; } = true;
    public bool People { get; set; } = true;

    public bool Sfw { get; set; } = true;
    public bool Sketchy { get; set; } = false;
    public bool Nsfw { get; set; } = false;

    public string TopRange { get; set; } = "1M";
    public string AtLeast { get; set; } = "1920x1080";
    public string Ratios { get; set; } = "16x9";

    /// Пусто в файле — настройки от старой версии, где был только список Ratios.
    public string? RatioMode { get; set; }

    [JsonIgnore]
    public string Mode
    {
        get => RatioMode ?? (Ratios == "" ? RatioSelection.ModeAny : RatioSelection.ModeCustom);
        set => RatioMode = value;
    }

    /// Формы экранов подставляет приложение: сюда не тянем ни COM, ни WinForms.
    public static Func<string> ScreenRatios { get; set; } = () => "";
    [JsonIgnore] public bool AnyCategory => General || Anime || People;
    [JsonIgnore] public bool AnyPurity => Sfw || Sketchy || Nsfw;
    [JsonIgnore] public bool IntervalValid => IntervalMinutes >= MinInterval && IntervalMinutes <= MaxInterval;

    public const int MinInterval = 1;
    public const int MaxInterval = 1440;

    static readonly string[] Modes =
    {
        RatioSelection.ModeScreen, RatioSelection.ModeAny, RatioSelection.ModeLandscape,
        RatioSelection.ModePortrait, RatioSelection.ModeCustom,
    };

    static readonly string[] TopRanges = { "1d", "3d", "1w", "1M", "3M", "6M", "1y" };

    public int IntervalMinutes { get; set; } = 15;
    public bool PerMonitor { get; set; } = false;
    public bool FavoritesOnly { get; set; } = false;
    public string CacheDir { get; set; } = DefaultCacheDir;
    public string FavoritesDir { get; set; } = DefaultFavoritesDir;

    public string BuildQuery()
    {
        bool nsfw = Nsfw && ApiKey != "";
        var q = $"sorting=toplist&topRange={TopRange}" +
                $"&categories={B(General)}{B(Anime)}{B(People)}" +
                $"&purity={B(Sfw)}{B(Sketchy)}{B(nsfw)}";
        if (AtLeast != "") q += "&atleast=" + Uri.EscapeDataString(AtLeast);

        var ratios = RatioSelection.Query(Mode, Ratios, ScreenRatios());
        if (ratios != "") q += "&ratios=" + string.Join(",", RatioSelection.Parse(ratios).Select(Uri.EscapeDataString));

        return q;
    }

    static char B(bool b) => b ? '1' : '0';

    /// Новая установка: пропорции берём от экрана. У старых настроек режима нет,
    /// и там остаётся их список, иначе фильтр сменился бы сам собой.
    static AppSettings Fresh() => new() { RatioMode = RatioSelection.ModeScreen, Ratios = "" };

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this))!;

    public static AppSettings Load()
    {
        MigrateFromOldName();
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? Fresh()).Normalized();
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        return Fresh();
    }

    /// Файл настроек правят руками и он может быть повреждён, поэтому значения
    /// приводятся к допустимым здесь, на входе. Дальше коду можно им доверять.
    public AppSettings Normalized()
    {
        IntervalMinutes = Math.Clamp(IntervalMinutes, MinInterval, MaxInterval);

        if (!AnyCategory) General = true;
        if (!AnyPurity) Sfw = true;

        if (!TopRanges.Contains(TopRange)) TopRange = "1M";
        if (RatioMode != null && !Modes.Contains(RatioMode)) RatioMode = null;
        Ratios = string.Join(",", RatioSelection.Parse(Ratios).Where(r => !RatioSelection.IsKeyword(r)));

        CacheDir = Folder(CacheDir, DefaultCacheDir);
        FavoritesDir = Folder(FavoritesDir, DefaultFavoritesDir);

        // Общая папка означала бы, что очистка кэша стирает избранное
        if (Cache.SamePath(CacheDir, FavoritesDir))
        {
            FavoritesDir = Cache.SamePath(CacheDir, DefaultFavoritesDir)
                ? Path.Combine(AppDir, "favorites-alt")
                : DefaultFavoritesDir;
        }

        return this;
    }

    static string Folder(string path, string fallback)
    {
        try { return path.Trim() == "" ? fallback : Path.GetFullPath(path); }
        catch (Exception ex) { Debug.WriteLine(ex); return fallback; }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppDir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, FilePath, overwrite: true);
    }

    static void MigrateFromOldName()
    {
        var oldDir = Path.Combine(Path.GetDirectoryName(AppDir)!, "WallhavenTray");
        if (!Directory.Exists(oldDir) || Directory.Exists(AppDir)) return;
        try
        {
            Directory.Move(oldDir, AppDir);

            var file = Path.Combine(AppDir, "settings.json");
            if (File.Exists(file))
                File.WriteAllText(file, File.ReadAllText(file).Replace(
                    JsonSerializer.Serialize(oldDir).Trim('"'), JsonSerializer.Serialize(AppDir).Trim('"')));
            Autostart.RemoveLegacy();
        }
        catch { }
    }

    static string Protect(string s) => s == "" ? "" :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));

    static string Unprotect(string s)
    {
        if (s == "") return "";
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser));
        }
        catch { return ""; }
    }
}
