using Avalonia.Controls;

namespace QQDatabaseExplorer.Services;

/// <summary>
/// 能承载窗口内 Material 对话框的窗口. 对话框控件只需在窗口的可视树里;
/// 它们自己画在窗口的弹出覆盖层上
/// </summary>
public interface IOverlayHost
{
    void AddOverlay(Control overlay);

    void RemoveOverlay(Control overlay);
}
