using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using System.Linq;
using Material3Expressive.Baseline;
using Material3Expressive.Foundation.Tokens;
using Color = Avalonia.Media.Color;
using SysColor = Material3Expressive.Tokens.MaterialTokens.Sys.Color;

namespace QQDatabaseExplorer.Services;

/// <summary>
/// 全局共享的 M3 颜色画刷. 样式里用 <c>{m3:Token}</c> 会给每个元素的每个属性各建一个 MultiBinding,
/// 一页消息有几千个, 打开会话时 UI 线程会卡几百毫秒. 这里每种颜色只建一个画刷放进 Application 资源
/// (键为 "M3.颜色名", 在 App.axaml 里声明), 样式用 StaticResource 引用同一个对象; 换明暗或主题色时
/// 只改这些画刷的颜色, 界面会跟着重绘
/// </summary>
public static class M3Palette
{
    private static readonly (string Name, MaterialTokenKey Key)[] Roles =
    [
        ("Primary", SysColor.Primary),
        ("OnPrimary", SysColor.OnPrimary),
        ("PrimaryContainer", SysColor.PrimaryContainer),
        ("OnPrimaryContainer", SysColor.OnPrimaryContainer),
        ("PrimarySelection", SysColor.Primary),
        ("Secondary", SysColor.Secondary),
        ("SecondaryContainer", SysColor.SecondaryContainer),
        ("OnSecondaryContainer", SysColor.OnSecondaryContainer),
        ("Tertiary", SysColor.Tertiary),
        ("TertiaryContainer", SysColor.TertiaryContainer),
        ("OnTertiaryContainer", SysColor.OnTertiaryContainer),
        ("Error", SysColor.Error),
        ("ErrorContainer", SysColor.ErrorContainer),
        ("OnErrorContainer", SysColor.OnErrorContainer),
        ("Surface", SysColor.Surface),
        ("SurfaceBright", SysColor.SurfaceBright),
        ("SurfaceContainerLowest", SysColor.SurfaceContainerLowest),
        ("SurfaceContainerLow", SysColor.SurfaceContainerLow),
        ("SurfaceContainer", SysColor.SurfaceContainer),
        ("SurfaceContainerHigh", SysColor.SurfaceContainerHigh),
        ("SurfaceContainerHighest", SysColor.SurfaceContainerHighest),
        ("OnSurface", SysColor.OnSurface),
        ("OnSurfaceVariant", SysColor.OnSurfaceVariant),
        ("Outline", SysColor.Outline),
        ("OutlineVariant", SysColor.OutlineVariant),
        ("Scrim", SysColor.Scrim),
    ];

    private static readonly List<(SolidColorBrush Brush, MaterialTokenKey Key)> Brushes = [];
    private static Application? _app;
    private static ITokenSource? _scheme;

    /// <summary>在 App 加载完 XAML 后调用一次: 取出 App.axaml 里声明的画刷并填上颜色</summary>
    public static void Attach(Application app)
    {
        _app = app;
        foreach (var (name, key) in Roles)
        {
            if (app.Resources.TryGetResource("M3." + name, null, out var value) && value is SolidColorBrush brush)
                Brushes.Add((brush, key));
        }

        // 颜色来自 App.axaml 里 MaterialResource 下的 ColorScheme, 它变了 (换种子色, 风格, 对比度) 会发 Changed
        _scheme = app.Resources.MergedDictionaries.OfType<MaterialResource>()
            .SelectMany(static resource => resource.Children.OfType<ColorScheme>())
            .FirstOrDefault();
        if (_scheme is not null)
            _scheme.Changed += (_, _) => Refresh();

        app.ActualThemeVariantChanged += (_, _) => Refresh();
        Refresh();
    }

    /// <summary>主题变化后重新取色. 配色方案的 token 可能在下一轮才更新, 所以再排队补一次</summary>
    public static void Refresh()
    {
        RefreshNow();
        Dispatcher.UIThread.Post(RefreshNow, DispatcherPriority.Background);
    }

    private static void RefreshNow()
    {
        if (_app is null || _scheme is null)
            return;

        foreach (var (brush, key) in Brushes)
        {
            if (_scheme.TryGetToken(key, _app.ActualThemeVariant, out var value) && value is Color color && brush.Color != color)
                brush.Color = color;
        }
    }
}
