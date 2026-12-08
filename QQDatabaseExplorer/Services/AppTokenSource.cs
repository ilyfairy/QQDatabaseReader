using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using Avalonia.Styling;
using Material3Expressive.Foundation.Tokens;
using static Material3Expressive.Tokens.MaterialTokens;

namespace QQDatabaseExplorer.Services;

/// <summary>
/// 本程序对 M3 组件 Token 的调整, 放在 MaterialResource 里紧凑密度之后.
/// 导航轨: 只有四个短标签, 标准的 80 显得空, 收窄到 72 (选中色块 56 不变, 两边各留 8)
/// </summary>
public sealed class AppTokenSource : ITokenSource
{
    public const double RailWidth = 72;

    private static readonly FrozenDictionary<MaterialTokenKey, object> Values = new Dictionary<MaterialTokenKey, object>
    {
        [Comp.NavigationRail.NarrowContainerWidth] = RailWidth,
    }.ToFrozenDictionary();

    public bool TryGetToken(MaterialTokenKey key, ThemeVariant? theme, out object value) => Values.TryGetValue(key, out value!);

    public event EventHandler? Changed { add { } remove { } }
}

/// <summary>
/// 只挂在会话列表上的 Token 调整: 列表项静止形状和悬停一样 (12). 库默认静止 4, 悬停时用动画变到 12,
/// 指针刚移上去的一瞬间高亮块是方的再变圆; 会话行平时底色透明, 静止形状看不见, 直接用悬停的形状.
/// 用 Token 而不是逐项设 ListItem.Shapes: 后者每次切换会话要多卡几十毫秒. 不放进全局的
/// AppTokenSource, 因为分段列表 (设置, 导出格式) 中间的小圆角也用这个 Token
/// </summary>
public sealed class ConversationListTokenSource : ITokenSource
{
    private static readonly FrozenDictionary<MaterialTokenKey, object> Values = new Dictionary<MaterialTokenKey, object>
    {
        [Comp.ListItem.Shape] = new Avalonia.CornerRadius(12),
    }.ToFrozenDictionary();

    public bool TryGetToken(MaterialTokenKey key, ThemeVariant? theme, out object value) => Values.TryGetValue(key, out value!);

    public event EventHandler? Changed { add { } remove { } }
}
