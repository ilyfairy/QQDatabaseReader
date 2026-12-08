using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using QQDatabaseExplorer.Models;

namespace QQDatabaseExplorer.Services;

public class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public AppSettings Settings { get; private set; } = new();

    public static string ConfigFilePath => Path.Combine(AppContext.BaseDirectory, "appconfig.json");

    public event EventHandler? SettingsChanged;

    public void Load()
    {
        if (!File.Exists(ConfigFilePath))
            return;

        try
        {
            var json = File.ReadAllText(ConfigFilePath);
            Settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            Migrate(json);
        }
        catch
        {
            Settings = new AppSettings();
        }
    }

    /// <summary>
    /// 旧设置文件补默认值. 版本 1: 高亮 @人 改为默认打开, 旧版本的文件里总是存着 false (以前的默认值),
    /// 分不出是不是用户关的, 所以升级时打开一次
    /// </summary>
    private void Migrate(string json)
    {
        if (json.Contains("\"SettingsVersion\"", StringComparison.Ordinal) && Settings.SettingsVersion >= AppSettings.CurrentVersion)
            return;

        Settings.HighlightMentions = true;
        Settings.SettingsVersion = AppSettings.CurrentVersion;
        Save();
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(Settings, JsonOptions);
        File.WriteAllText(ConfigFilePath, json);
    }

    public bool AlwaysShowMessageTime
    {
        get => Settings.AlwaysShowMessageTime;
        set
        {
            if (Settings.AlwaysShowMessageTime == value)
                return;

            Settings.AlwaysShowMessageTime = value;
            Save();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool HighlightMentions
    {
        get => Settings.HighlightMentions;
        set
        {
            if (Settings.HighlightMentions == value)
                return;

            Settings.HighlightMentions = value;
            Save();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string ThemeSeed
    {
        get => Settings.ThemeSeed;
        set => Update(Settings.ThemeSeed, value, v => Settings.ThemeSeed = v);
    }

    public string ThemeVariant
    {
        get => Settings.ThemeVariant;
        set => Update(Settings.ThemeVariant, value, v => Settings.ThemeVariant = v);
    }

    public string ThemeMode
    {
        get => Settings.ThemeMode;
        set => Update(Settings.ThemeMode, value, v => Settings.ThemeMode = v);
    }

    public double ThemeContrast
    {
        get => Settings.ThemeContrast;
        set => Update(Settings.ThemeContrast, value, v => Settings.ThemeContrast = v);
    }

    /// <summary>某个选择按钮上次所在的目录, 没有记录时为 null</summary>
    public string? GetPickerFolder(string key) =>
        Settings.PickerFolders.TryGetValue(key, out var folder) ? folder : null;

    /// <summary>记下选择按钮这次所在的目录. 不是界面上的设置, 不发 SettingsChanged</summary>
    public void SetPickerFolder(string key, string folder)
    {
        if (GetPickerFolder(key) == folder)
            return;

        Settings.PickerFolders[key] = folder;
        try
        {
            Save();
        }
        catch (Exception)
        {
            // 程序目录不可写时只在本次运行内记住
        }
    }

    private void Update<T>(T current, T value, Action<T> set)
    {
        if (Equals(current, value))
            return;

        set(value);
        Save();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }
}
