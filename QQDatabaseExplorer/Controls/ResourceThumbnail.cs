using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace QQDatabaseExplorer.Controls;

/// <summary>
/// 聊天资源格子里的缩略图: 在后台按格子大小缩小解码 (原图可能有几千像素), 解好的图放进有上限的缓存.
/// 动图只显示第一帧. 资源页一次可能列出几千张图, 不能像消息里那样按原图解码
/// </summary>
public sealed class ResourceThumbnail : Control
{
    public static readonly StyledProperty<string?> SourcePathProperty =
        AvaloniaProperty.Register<ResourceThumbnail, string?>(nameof(SourcePath));

    public static readonly StyledProperty<Stretch> StretchProperty =
        Image.StretchProperty.AddOwner<ResourceThumbnail>();

    /// <summary>没有图片可显示 (没有路径或解码失败), 格子里显示占位说明</summary>
    public static readonly DirectProperty<ResourceThumbnail, bool> ShowsPlaceholderProperty =
        AvaloniaProperty.RegisterDirect<ResourceThumbnail, bool>(nameof(ShowsPlaceholder), static thumbnail => thumbnail.ShowsPlaceholder);

    // 解码后长边不超过 320 像素, 够 1.5 倍缩放下 200 DIP 的格子用
    private const int DecodeSize = 320;
    private const int CacheCapacity = 360;

    private static readonly LinkedList<(string Path, Bitmap Bitmap)> CacheOrder = new();
    private static readonly Dictionary<string, LinkedListNode<(string Path, Bitmap Bitmap)>> Cache = new(StringComparer.Ordinal);
    private static readonly HashSet<string> FailedPaths = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim DecodeGate = new(3);

    private Bitmap? _bitmap;
    private bool _showsPlaceholder;
    private CancellationTokenSource? _loadCancellation;

    static ResourceThumbnail()
    {
        AffectsRender<ResourceThumbnail>(StretchProperty);
        AffectsMeasure<ResourceThumbnail>(StretchProperty);
    }

    public ResourceThumbnail()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    public string? SourcePath
    {
        get => GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    public Stretch Stretch
    {
        get => GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    public bool ShowsPlaceholder
    {
        get => _showsPlaceholder;
        private set => SetAndRaise(ShowsPlaceholderProperty, ref _showsPlaceholder, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Load();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelLoad();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourcePathProperty && VisualRoot is not null)
            Load();
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap is not { } bitmap || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var sourceSize = bitmap.Size;
        var viewport = new Rect(Bounds.Size);
        var scale = Stretch.CalculateScaling(Bounds.Size, sourceSize, StretchDirection.Both);
        var scaled = sourceSize * scale;
        var destination = viewport.CenterRect(new Rect(scaled)).Intersect(viewport);
        var source = new Rect(sourceSize).CenterRect(new Rect(destination.Size / scale));
        context.DrawImage(bitmap, source, destination);
    }

    private void Load()
    {
        CancelLoad();
        var path = SourcePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            SetBitmap(null, placeholder: true);
            return;
        }

        if (TryGetCached(path, out var cached))
        {
            SetBitmap(cached, placeholder: false);
            return;
        }

        if (IsFailed(path))
        {
            SetBitmap(null, placeholder: true);
            return;
        }

        SetBitmap(null, placeholder: false);
        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        _ = LoadAsync(path, cancellation.Token);
    }

    private async Task LoadAsync(string path, CancellationToken cancellationToken)
    {
        Bitmap? bitmap;
        try
        {
            // 滚得很快时, 排队期间格子已经滚出去了, 直接放弃
            await DecodeGate.WaitAsync(cancellationToken);
            try
            {
                bitmap = await Task.Run(() => Decode(path), cancellationToken);
            }
            finally
            {
                DecodeGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (bitmap is null)
            MarkFailed(path);
        else
            AddToCache(path, bitmap);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!cancellationToken.IsCancellationRequested && SourcePath == path)
                SetBitmap(bitmap, placeholder: bitmap is null);
        });
    }

    private void SetBitmap(Bitmap? bitmap, bool placeholder)
    {
        _bitmap = bitmap;
        ShowsPlaceholder = placeholder;
        InvalidateVisual();
    }

    private void CancelLoad()
    {
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = null;
    }

    private static Bitmap? Decode(string path)
    {
        try
        {
            var size = LocalImageFile.TryGetImageSize(path);
            using var stream = LocalImageFile.OpenDisplayStream(path);
            if (size is not { } imageSize || Math.Max(imageSize.Width, imageSize.Height) <= DecodeSize)
                return new Bitmap(stream);

            return imageSize.Width >= imageSize.Height
                ? Bitmap.DecodeToWidth(stream, DecodeSize, BitmapInterpolationMode.MediumQuality)
                : Bitmap.DecodeToHeight(stream, DecodeSize, BitmapInterpolationMode.MediumQuality);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryGetCached(string path, out Bitmap bitmap)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(path, out var node))
            {
                CacheOrder.Remove(node);
                CacheOrder.AddFirst(node);
                bitmap = node.Value.Bitmap;
                return true;
            }
        }

        bitmap = null!;
        return false;
    }

    // 挤出缓存的位图不主动释放: 屏幕上的格子可能还在画它, 不再被引用后由 GC 回收
    private static void AddToCache(string path, Bitmap bitmap)
    {
        lock (Cache)
        {
            if (Cache.ContainsKey(path))
                return;

            Cache[path] = CacheOrder.AddFirst((path, bitmap));
            while (CacheOrder.Count > CacheCapacity && CacheOrder.Last is { } last)
            {
                CacheOrder.RemoveLast();
                Cache.Remove(last.Value.Path);
            }
        }
    }

    private static bool IsFailed(string path)
    {
        lock (FailedPaths)
            return FailedPaths.Contains(path);
    }

    private static void MarkFailed(string path)
    {
        lock (FailedPaths)
            FailedPaths.Add(path);
    }
}

/// <summary>按宽度和比例决定高度的容器, 让一排缩略图格子保持同样的宽高比</summary>
public sealed class AspectRatioBox : Decorator
{
    public static readonly StyledProperty<double> RatioProperty =
        AvaloniaProperty.Register<AspectRatioBox, double>(nameof(Ratio), 1.0);

    static AspectRatioBox()
    {
        AffectsMeasure<AspectRatioBox>(RatioProperty);
    }

    /// <summary>宽 / 高</summary>
    public double Ratio
    {
        get => GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 120 : availableSize.Width;
        var size = new Size(width, width / Math.Max(0.1, Ratio));
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
