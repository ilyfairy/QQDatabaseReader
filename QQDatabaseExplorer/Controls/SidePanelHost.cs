using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;

namespace QQDatabaseExplorer.Controls;

/// <summary>
/// 侧边面板的容器: 打开时从右边滑入并淡入, 关闭时滑出淡出后再隐藏. 动画用合成器在渲染线程上跑,
/// 打开时 UI 线程忙着生成面板内容也不会卡. 关闭时内容 (PanelContent) 往往已经被清空,
/// 这里先留着旧内容直到滑出结束. 隐藏后不留面板控件: 复用时换数据会让所有绑定和列表
/// 在点击时同步重算, 实测比下次打开时重新生成还慢
/// </summary>
public sealed class SidePanelHost : ContentControl
{
    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<SidePanelHost, bool>(nameof(IsOpen));

    public static readonly StyledProperty<object?> PanelContentProperty =
        AvaloniaProperty.Register<SidePanelHost, object?>(nameof(PanelContent));

    private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan CloseDuration = TimeSpan.FromMilliseconds(180);
    private const double SlideDistance = 48;

    private int _version;

    public SidePanelHost()
    {
        IsVisible = false;
    }

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public object? PanelContent
    {
        get => GetValue(PanelContentProperty);
        set => SetValue(PanelContentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PanelContentProperty)
        {
            // 关闭过程中内容被清空时先不换, 滑出结束后再清
            if (PanelContent is not null || !IsVisible)
                Content = PanelContent;
        }
        else if (change.Property == IsOpenProperty)
        {
            if (IsOpen)
                Open();
            else
                Close();
        }
    }

    private void Open()
    {
        _version++;
        Content = PanelContent;
        IsVisible = true;
        if (ElementComposition.GetElementVisual(this) is { } visual)
            Animate(visual, opening: true);
    }

    private async void Close()
    {
        var version = ++_version;
        if (!IsVisible)
            return;

        if (ElementComposition.GetElementVisual(this) is not { } visual)
        {
            Hide();
            return;
        }

        Animate(visual, opening: false);

        // 动画要等这一批合成提交后才开始. 关闭时 UI 线程还要重排消息列表, 提交可能被推迟,
        // 直接用定时器的话动画还没出现面板就隐藏了, 所以等这一批渲染出来后再计时
        try
        {
            await visual.Compositor.RequestCompositionBatchCommitAsync().Rendered;
        }
        catch (Exception)
        {
            // 渲染被取消 (窗口关闭等) 时直接隐藏
        }

        await Task.Delay(CloseDuration);
        if (version == _version && !IsOpen)
            Hide();
    }

    private void Hide()
    {
        IsVisible = false;
        Content = PanelContent;
    }

    private static void Animate(CompositionVisual visual, bool opening)
    {
        var compositor = visual.Compositor;
        var hiddenOffset = new Vector3D(SlideDistance, 0, 0);

        var slide = compositor.CreateVector3DKeyFrameAnimation();
        slide.Target = "Translation";
        slide.InsertKeyFrame(0f, opening ? hiddenOffset : default);
        slide.InsertKeyFrame(1f, opening ? default : hiddenOffset, opening ? new QuinticEaseOut() : new CubicEaseIn());
        slide.Duration = opening ? OpenDuration : CloseDuration;

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Target = "Opacity";
        fade.InsertKeyFrame(0f, opening ? 0f : 1f);
        fade.InsertKeyFrame(1f, opening ? 1f : 0f, opening ? new CubicEaseOut() : new LinearEasing());
        fade.Duration = opening ? TimeSpan.FromMilliseconds(200) : CloseDuration;

        visual.StartAnimation("Translation", slide);
        visual.StartAnimation("Opacity", fade);
    }
}
