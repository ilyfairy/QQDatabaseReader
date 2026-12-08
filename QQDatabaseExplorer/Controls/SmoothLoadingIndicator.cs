using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;
using MaterialShapes;
using MaterialShapes.Controls;

namespace QQDatabaseExplorer.Controls;

/// <summary>
/// 加载指示器: 浅色圆底里转动的 M3E 曲边形状. 旋转用合成器动画, 在渲染线程上跑,
/// UI 线程忙着生成消息时也不会停. 库自带的 LoadingIndicator 由 UI 线程逐帧驱动, 打开会话时会一卡一卡
/// </summary>
public sealed class SmoothLoadingIndicator : Border
{
    private readonly MaterialShapeView _shape;

    public SmoothLoadingIndicator()
    {
        // 先建形状: 设置 Width 会进 OnPropertyChanged, 那里要用到它
        _shape = new MaterialShapeView
        {
            Width = 32,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Shape = MaterialShapeCatalog.Cookie7Sided,
            Classes = { "smooth-loading-shape" },
        };
        Child = _shape;
        Classes.Add("smooth-loading");
        IsHitTestVisible = false;
        Width = 56;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // 子元素的合成层要等它自己挂上树后才有, 排队到这之后再开始
        Dispatcher.UIThread.Post(UpdateSpinning, DispatcherPriority.Loaded);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
        {
            UpdateSpinning();
        }
        else if (change.Property == WidthProperty && double.IsFinite(Width))
        {
            // 形状约占底圆的 57%, 和 56 / 32 的默认比例一致
            _shape.Width = _shape.Height = Math.Round(Width * 0.57);
            CornerRadius = new CornerRadius(Width / 2);
            Height = Width;
            UpdateSpinning();
        }
    }

    /// <summary>可见时转, 隐藏时停. 无限循环的合成动画不停的话, 渲染线程会一直出帧</summary>
    private void UpdateSpinning()
    {
        if (ElementComposition.GetElementVisual(_shape) is not { } visual)
            return;

        if (!IsEffectivelyVisible)
        {
            visual.StopAnimation("RotationAngle");
            return;
        }

        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.Target = "RotationAngle";
        animation.InsertKeyFrame(0f, 0f);
        animation.InsertKeyFrame(1f, (float)(Math.PI * 2), new LinearEasing());
        animation.Duration = TimeSpan.FromSeconds(1.6);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.CenterPoint = new Vector3D(_shape.Width / 2, _shape.Height / 2, 0);
        visual.StartAnimation("RotationAngle", animation);
    }
}
