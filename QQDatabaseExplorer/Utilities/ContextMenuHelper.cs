using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Material3Expressive.Components;
using MaterialSymbols;
using MaterialSymbols.Avalonia;

namespace QQDatabaseExplorer.Utilities;

public static class ContextMenuHelper
{
    /// <summary>
    /// 在鼠标位置打开右键菜单. 调用方照旧拼好 ContextMenu 的菜单项, 这里改用 MaterialMenuFlyout 显示,
    /// 有 M3 的缩放和淡入动画; 原生 ContextMenu 是静态弹出的
    /// </summary>
    public static void Open(Control owner, ContextMenu contextMenu)
    {
        var items = TakeItems(contextMenu);
        if (items.Count == 0)
            return;

        foreach (var item in items)
        {
            if (item is MenuItem { Icon: null, Header: string header } menuItem && PickIcon(header) is { } icon)
                menuItem.Icon = new MaterialSymbol { Symbol = icon, Style = IconStyle.Rounded, Width = 20, Height = 20 };
        }

        ApplyEdgeShapes(items);

        var flyout = new MaterialMenuFlyout
        {
            ItemsSource = items,
            // 菜单四周有给阴影留的边距 (Styles/Common.axaml 的 MenuFlyoutPresenter), 往回偏同样距离
            HorizontalOffset = -MenuShadowMargin,
            VerticalOffset = -MenuShadowMargin,
        };
        flyout.ShowAt(owner, showAtPointer: true);
    }

    private const double MenuShadowMargin = 12;

    // 菜单外框圆角 16 (Menu.VerticalShape), 项左右缩进 4 (Menu.ItemMargin), 项默认圆角 4 (Menu.ItemShape)
    private const double MenuCorner = 16;
    private const double ItemInset = 4;
    private const double ItemCorner = 4;

    /// <summary>
    /// 第一项的上角和最后一项的下角跟着外框走 (外框圆角减去缩进), 否则悬停时高亮块是小圆角,
    /// 和外框的大圆角对不上. 中间的项保持默认小圆角
    /// </summary>
    private static void ApplyEdgeShapes(List<object> items)
    {
        var menuItems = items.OfType<MenuItem>().Where(static item => item.IsVisible).ToArray();
        if (menuItems.Length == 0)
            return;

        const double edge = MenuCorner - ItemInset;
        for (var i = 0; i < menuItems.Length; i++)
        {
            var top = i == 0 ? edge : ItemCorner;
            var bottom = i == menuItems.Length - 1 ? edge : ItemCorner;
            if (top != ItemCorner || bottom != ItemCorner)
                menuItems[i].CornerRadius = new Avalonia.CornerRadius(top, top, bottom, bottom);
        }
    }

    /// <summary>
    /// 按菜单项文字配图标, 和其他 M3 菜单一样每项都有前导图标. 右键菜单的项分散在很多地方拼,
    /// 统一在这里补, 调用方显式设置的 Icon 优先
    /// </summary>
    private static MaterialSymbolCodepoint? PickIcon(string header) => header switch
    {
        _ when header.StartsWith("分析 Protobuf") => MaterialSymbolCodepoint.DataObject,
        _ when header.StartsWith("复制链接") => MaterialSymbolCodepoint.Link,
        _ when header.StartsWith("复制图片") => MaterialSymbolCodepoint.Image,
        _ when header.StartsWith("复制视频") => MaterialSymbolCodepoint.Movie,
        _ when header.StartsWith("复制文件") => MaterialSymbolCodepoint.Description,
        _ when header.Contains("QQ号") || header.Contains("群号") || header.Contains("ID") => MaterialSymbolCodepoint.Tag,
        _ when header.StartsWith("复制") => MaterialSymbolCodepoint.ContentCopy,
        _ when header.StartsWith("导出") => MaterialSymbolCodepoint.Download,
        _ when header.StartsWith("打开视频") => MaterialSymbolCodepoint.PlayCircle,
        _ when header.StartsWith("定位文件") => MaterialSymbolCodepoint.FolderOpen,
        _ when header.StartsWith("定位") || header.Contains("跳转") => MaterialSymbolCodepoint.MyLocation,
        _ => null,
    };

    private static List<object> TakeItems(ContextMenu contextMenu)
    {
        // 菜单项控件只能有一个父级, 先从 ContextMenu 里取出来再交给新菜单
        List<object> items;
        if (contextMenu.ItemsSource is IEnumerable source)
        {
            items = source.Cast<object>().ToList();
            contextMenu.ItemsSource = null;
        }
        else
        {
            items = contextMenu.Items.Cast<object>().ToList();
            contextMenu.Items.Clear();
        }

        return items;
    }
}
