using System.Collections.Generic;

namespace QQDatabaseExplorer.Models;

public class AppSettings
{
    public bool AlwaysShowMessageTime { get; set; }
    /// <summary>消息里的 @人 用主题色显示, 默认打开</summary>
    public bool HighlightMentions { get; set; } = true;

    /// <summary>设置文件的格式版本, 用于给旧文件补上后来改过的默认值</summary>
    public int SettingsVersion { get; set; } = AppSettings.CurrentVersion;

    public const int CurrentVersion = 1;

    /// <summary>Material 配色方案的种子色, #RRGGBB</summary>
    public string ThemeSeed { get; set; } = ThemeDefaults.Seed;

    /// <summary>MaterialColorUtilities 配色风格的名字 (TonalSpot, Vibrant, Expressive...)</summary>
    public string ThemeVariant { get; set; } = ThemeDefaults.Variant;

    /// <summary>system (跟随系统), light 或 dark</summary>
    public string ThemeMode { get; set; } = ThemeDefaults.Mode;

    /// <summary>对比度 -1..1, 0 为标准对比度</summary>
    public double ThemeContrast { get; set; }

    /// <summary>
    /// 每个选择文件/目录按钮上次所在的目录, 键见 Utilities/FilePickers. 下次打开从这里开始,
    /// 各按钮互不影响 (系统对话框默认整个程序共用一个 "上次位置")
    /// </summary>
    public Dictionary<string, string> PickerFolders { get; set; } = new();
}

public static class ThemeDefaults
{
    public const string Seed = "#8B6FF0";
    public const string Variant = "Vibrant";
    public const string Mode = "system";
}
