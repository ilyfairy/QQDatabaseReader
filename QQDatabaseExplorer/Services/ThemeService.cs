using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Material3Expressive.Baseline;
using Material3Expressive.Foundation.Tokens;
using MaterialColorUtilities.DynamicColors;

namespace QQDatabaseExplorer.Services;

/// <summary>
/// 把外观设置 (种子色, 配色风格, 明暗, 对比度) 应用到 Material 配色方案.
/// 应用里的所有 token 都跟随配色方案, 所以改了它整个界面都会重绘
/// </summary>
public sealed class ThemeService
{
    private readonly AppSettingsService _settings;

    public ThemeService(AppSettingsService settings)
    {
        _settings = settings;
        _settings.SettingsChanged += (_, _) => Apply();
    }

    public static Variant[] Variants { get; } =
        [Variant.TonalSpot, Variant.Vibrant, Variant.Expressive, Variant.Neutral, Variant.Monochrome, Variant.Content, Variant.Fidelity, Variant.Rainbow, Variant.FruitSalad];

    /// <summary>设置里提供的主题色, 即 Foundation Sunshine 的预设; 默认种子色是紫罗兰</summary>
    public static IReadOnlyList<(string Name, string Seed)> SeedPresets { get; } =
    [
        ("红", "#E0443E"), ("橙", "#F2833A"), ("琥珀", "#E8A33D"), ("黄", "#E8B900"), ("绿", "#3FAE7A"),
        ("青", "#2AB3AD"), ("蓝", "#4A9EFF"), ("紫", Models.ThemeDefaults.Seed), ("粉", "#EC4F93"), ("玫瑰", "#D4A5A5"),
    ];

    public void Apply()
    {
        if (Application.Current is not { } app)
            return;

        if (FindScheme(app) is { } scheme)
        {
            scheme.Seed = Color.TryParse(_settings.ThemeSeed, out var seed) ? seed : Color.Parse(Models.ThemeDefaults.Seed);
            scheme.Variant = Enum.TryParse<Variant>(_settings.ThemeVariant, out var variant) ? variant : Variant.Vibrant;
            scheme.ContrastLevel = Math.Clamp(_settings.ThemeContrast, -1, 1);
        }

        app.RequestedThemeVariant = _settings.ThemeMode switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        // 共享画刷不会自己跟着配色方案变, 要重新取色
        M3Palette.Refresh();
    }

    private static ColorScheme? FindScheme(Application app)
    {
        return app.Resources.MergedDictionaries.OfType<MaterialResource>()
            .SelectMany(static resource => resource.Children.OfType<ColorScheme>())
            .FirstOrDefault();
    }
}
