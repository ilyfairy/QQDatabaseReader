using Avalonia.Controls;

namespace QQDatabaseExplorer.Views;

public partial class MessageFilterPanel : UserControl
{
    // 滑入滑出由外层的 SidePanelHost 用合成动画完成 (渲染线程), 这里不再自己做动画
    public MessageFilterPanel()
    {
        InitializeComponent();
    }
}
