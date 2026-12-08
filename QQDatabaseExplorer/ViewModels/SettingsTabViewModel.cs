using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Services;

namespace QQDatabaseExplorer.ViewModels;

public partial class SettingsTabViewModel : ViewModelBase
{
    public const string ProjectUrl = "https://github.com/ilyfairy/QQDatabaseReader";

    /// <summary>各配色风格的中文名和一句话说明, 顺序同 <see cref="ThemeService.Variants"/></summary>
    private static readonly Dictionary<string, (string Name, string Description)> VariantTexts = new()
    {
        ["TonalSpot"] = ("柔和", "Material 的默认配色, 饱和度较低"),
        ["Vibrant"] = ("鲜艳", "主色更饱和, 默认使用"),
        ["Expressive"] = ("表现", "色相有偏移, 更有个性"),
        ["Neutral"] = ("中性", "接近灰色, 只带一点主题色"),
        ["Monochrome"] = ("单色", "只用灰阶"),
        ["Content"] = ("内容", "贴近主题色本身"),
        ["Fidelity"] = ("保真", "尽量还原主题色"),
        ["Rainbow"] = ("彩虹", "强调色跨越不同色相"),
        ["FruitSalad"] = ("缤纷", "多种色相搭配"),
    };

    private readonly AppSettingsService _appSettingsService;

    [ObservableProperty]
    public partial bool AlwaysShowMessageTime { get; set; }

    [ObservableProperty]
    public partial bool HighlightMentions { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SeedText))]
    [NotifyPropertyChangedFor(nameof(IsDefaultAppearance))]
    public partial string ThemeSeed { get; set; } = ThemeDefaults.Seed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedVariant))]
    [NotifyPropertyChangedFor(nameof(IsDefaultAppearance))]
    public partial string ThemeVariant { get; set; } = ThemeDefaults.Variant;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemMode))]
    [NotifyPropertyChangedFor(nameof(IsLightMode))]
    [NotifyPropertyChangedFor(nameof(IsDarkMode))]
    [NotifyPropertyChangedFor(nameof(IsDefaultAppearance))]
    public partial string ThemeMode { get; set; } = ThemeDefaults.Mode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContrastText))]
    [NotifyPropertyChangedFor(nameof(IsDefaultAppearance))]
    public partial double ThemeContrast { get; set; }

    public SettingsTabViewModel(AppSettingsService appSettingsService)
    {
        _appSettingsService = appSettingsService;
        Seeds = ThemeService.SeedPresets.Select(static preset => new ThemeSeedOption(preset.Name, preset.Seed)).ToArray();
        Variants = ThemeService.Variants
            .Select(static variant => variant.ToString())
            .Select(static key => VariantTexts.TryGetValue(key, out var text)
                ? new ThemeVariantOption(key, text.Name, text.Description)
                : new ThemeVariantOption(key, key, string.Empty))
            .ToArray();

        SyncFromService();
        _appSettingsService.SettingsChanged += (_, _) => SyncFromService();
    }

    /// <summary>以色板显示的预设主题色</summary>
    public IReadOnlyList<ThemeSeedOption> Seeds { get; }

    /// <summary>Scheme variants offered in the 配色风格 menu</summary>
    public IReadOnlyList<ThemeVariantOption> Variants { get; }

    public ThemeVariantOption SelectedVariant =>
        Variants.FirstOrDefault(option => option.Key == ThemeVariant) ??
        Variants.First(static option => option.Key == ThemeDefaults.Variant);

    /// <summary>预设色的名字; 在 appconfig.json 里手动设置的颜色则显示颜色值本身</summary>
    public string SeedText =>
        Seeds.FirstOrDefault(seed => string.Equals(seed.Seed, ThemeSeed, StringComparison.OrdinalIgnoreCase))?.Name ??
        ThemeSeed.ToUpperInvariant();

    public bool IsSystemMode => ThemeMode is not ("light" or "dark");

    public bool IsLightMode => ThemeMode == "light";

    public bool IsDarkMode => ThemeMode == "dark";

    public string ContrastText => ThemeContrast switch
    {
        <= -0.75 => "低",
        < -0.25 => "较低",
        < 0.25 => "标准",
        < 0.75 => "中",
        _ => "高",
    };

    public bool IsDefaultAppearance =>
        string.Equals(ThemeSeed, ThemeDefaults.Seed, StringComparison.OrdinalIgnoreCase) &&
        ThemeVariant == ThemeDefaults.Variant &&
        ThemeMode == ThemeDefaults.Mode &&
        ThemeContrast == 0;

    public string AppName => "QQDatabaseExplorer";

    public string VersionText { get; } = CreateVersionText();

    public string ProjectUrlText => ProjectUrl.Replace("https://", string.Empty, StringComparison.Ordinal);

    [RelayCommand]
    private void SelectSeed(ThemeSeedOption option) => ThemeSeed = option.Seed;

    [RelayCommand]
    private void SelectVariant(ThemeVariantOption option) => ThemeVariant = option.Key;

    [RelayCommand]
    private void SetThemeMode(string mode) => ThemeMode = mode;

    [RelayCommand(CanExecute = nameof(CanResetAppearance))]
    private void ResetAppearance()
    {
        ThemeSeed = ThemeDefaults.Seed;
        ThemeVariant = ThemeDefaults.Variant;
        ThemeMode = ThemeDefaults.Mode;
        ThemeContrast = 0;
    }

    private bool CanResetAppearance() => !IsDefaultAppearance;

    partial void OnAlwaysShowMessageTimeChanged(bool value) => _appSettingsService.AlwaysShowMessageTime = value;

    partial void OnHighlightMentionsChanged(bool value) => _appSettingsService.HighlightMentions = value;

    partial void OnThemeSeedChanged(string value)
    {
        _appSettingsService.ThemeSeed = value;
        foreach (var seed in Seeds)
            seed.IsSelected = string.Equals(seed.Seed, value, StringComparison.OrdinalIgnoreCase);
        ResetAppearanceCommand.NotifyCanExecuteChanged();
    }

    partial void OnThemeVariantChanged(string value)
    {
        _appSettingsService.ThemeVariant = value;
        foreach (var variant in Variants)
            variant.IsSelected = variant.Key == value;
        ResetAppearanceCommand.NotifyCanExecuteChanged();
    }

    partial void OnThemeModeChanged(string value)
    {
        _appSettingsService.ThemeMode = value;
        ResetAppearanceCommand.NotifyCanExecuteChanged();
    }

    partial void OnThemeContrastChanged(double value)
    {
        _appSettingsService.ThemeContrast = value;
        ResetAppearanceCommand.NotifyCanExecuteChanged();
    }

    private void SyncFromService()
    {
        AlwaysShowMessageTime = _appSettingsService.AlwaysShowMessageTime;
        HighlightMentions = _appSettingsService.HighlightMentions;
        ThemeSeed = _appSettingsService.ThemeSeed;
        ThemeVariant = _appSettingsService.ThemeVariant;
        ThemeMode = _appSettingsService.ThemeMode;
        ThemeContrast = _appSettingsService.ThemeContrast;

        // 生成的 setter 遇到相同的值会跳过, 所以选中标记要显式同步一次
        foreach (var seed in Seeds)
            seed.IsSelected = string.Equals(seed.Seed, ThemeSeed, StringComparison.OrdinalIgnoreCase);
        foreach (var variant in Variants)
            variant.IsSelected = variant.Key == ThemeVariant;
    }

    /// <summary>由 informational version 生成 "版本 1.0.0 (1a2b3c4)", 提交号取短格式</summary>
    private static string CreateVersionText()
    {
        var assembly = typeof(SettingsTabViewModel).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString()
                      ?? "未知";
        var plus = version.IndexOf('+');
        if (plus < 0)
            return $"版本 {version}";

        var revision = version[(plus + 1)..];
        return $"版本 {version[..plus]} ({(revision.Length > 7 ? revision[..7] : revision)})";
    }
}

/// <summary>一个预设主题色</summary>
public partial class ThemeSeedOption : ObservableObject
{
    public ThemeSeedOption(string name, string seed)
    {
        Name = name;
        Seed = seed;
        var color = Color.Parse(seed);
        Brush = new ImmutableSolidColorBrush(color);

        // 对勾在黄色这类浅色色板上也要看得清
        var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255;
        CheckBrush = new ImmutableSolidColorBrush(luminance > 0.6 ? Color.FromRgb(0x1C, 0x1B, 0x1F) : Colors.White);
    }

    public string Name { get; }

    public string Seed { get; }

    public IBrush Brush { get; }

    public IBrush CheckBrush { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>配色风格及其中文名</summary>
public partial class ThemeVariantOption(string key, string name, string description) : ObservableObject
{
    public string Key { get; } = key;

    public string Name { get; } = name;

    public string Description { get; } = description;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
