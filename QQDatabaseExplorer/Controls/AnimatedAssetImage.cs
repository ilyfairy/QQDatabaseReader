using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Labs.Gif;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using QQDatabaseReader.Archives;

namespace QQDatabaseExplorer.Controls;

public class AnimatedAssetImage : ContentControl
{
    public static readonly StyledProperty<string?> SourcePathProperty =
        AvaloniaProperty.Register<AnimatedAssetImage, string?>(nameof(SourcePath));

    public static readonly StyledProperty<Stretch> StretchProperty =
        Image.StretchProperty.AddOwner<AnimatedAssetImage>();

    private static readonly ConcurrentDictionary<string, Lazy<Bitmap?>> StaticBitmapCache = new();
    private static readonly ConcurrentDictionary<string, Lazy<ApngAnimation?>> ApngCache = new();
    private int _loadVersion;
    private GifStreamSource? _gifSource;
    private Stream? _gifStream;
    private CancellationTokenSource? _animationCancellationTokenSource;
    private bool _isAttached;

    public AnimatedAssetImage()
    {
        UseLayoutRounding = true;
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

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        RenderSource();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        ClearSource();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SourcePathProperty)
        {
            RenderSource();
        }
        else if (change.Property == StretchProperty)
        {
            ApplyStretch();
        }
    }

    private void RenderSource()
    {
        ClearSource();

        if (!_isAttached || string.IsNullOrWhiteSpace(SourcePath))
            return;

        try
        {
            if (SourcePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            {
                Content = CreateGifImage(SourcePath);
                return;
            }

            // 第一次用到的图片在后台线程解码, 解码好的直接显示. 打开会话时一页里常有几十个表情,
            // 在 UI 线程逐个解码会让界面卡住
            // 有些表情的 apng 目录里其实是普通的静态 PNG (例如 74 太阳, 没有 acTL), 解不出动画时按静态图显示
            if (IsApngAsset(SourcePath))
            {
                if (TryGetLoaded(ApngCache, SourcePath, out var animation))
                {
                    if (animation is not null)
                        Content = CreateApngImage(animation);
                    else if (TryGetLoaded(StaticBitmapCache, SourcePath, out _))
                        Content = CreateStaticImage(SourcePath);
                    return;
                }

                _ = LoadInBackgroundAsync(SourcePath, static path =>
                    GetApngAnimation(path) is not null || GetStaticBitmap(path) is not null);
                return;
            }

            if (TryGetLoaded(StaticBitmapCache, SourcePath, out _))
            {
                Content = CreateStaticImage(SourcePath);
                return;
            }

            _ = LoadInBackgroundAsync(SourcePath, static path => GetStaticBitmap(path) is not null);
        }
        catch
        {
            Content = null;
        }
    }

    private GifImage CreateGifImage(string sourcePath)
    {
        var stream = ArchiveFile.OpenRead(sourcePath);
        try
        {
            _gifSource = GifStreamSource.FromStream(stream);
            _gifStream = stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        var image = new GifImage
        {
            Source = _gifSource,
            IterationCount = IterationCount.Infinite,
            Stretch = Stretch,
            StretchDirection = StretchDirection.Both,
            ClipToBounds = false,
            UseLayoutRounding = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    private Image CreateApngImage(ApngAnimation animation)
    {
        var image = new Image
        {
            Source = animation.Frames[0].Bitmap,
            Stretch = Stretch,
            ClipToBounds = false,
            UseLayoutRounding = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);

        _animationCancellationTokenSource = new CancellationTokenSource();
        _ = PlayApngAsync(image, animation, _animationCancellationTokenSource.Token);
        return image;
    }

    private Image CreateStaticImage(string sourcePath)
    {
        var image = new Image
        {
            Source = GetStaticBitmap(sourcePath),
            Stretch = Stretch,
            ClipToBounds = false,
            UseLayoutRounding = true,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    private void ApplyStretch()
    {
        switch (Content)
        {
            case Image image:
                image.Stretch = Stretch;
                break;
            case GifImage gifImage:
                gifImage.Stretch = Stretch;
                break;
        }
    }

    private void ClearSource()
    {
        Content = null;
        _gifSource?.Dispose();
        _gifSource = null;
        _gifStream?.Dispose();
        _gifStream = null;
        _animationCancellationTokenSource?.Cancel();
        _animationCancellationTokenSource?.Dispose();
        _animationCancellationTokenSource = null;
    }

    private static bool TryGetLoaded<T>(ConcurrentDictionary<string, Lazy<T?>> cache, string path, out T? value)
        where T : class
    {
        if (cache.TryGetValue(path, out var lazy) && lazy.IsValueCreated)
        {
            value = lazy.Value;
            return true;
        }

        value = null;
        return false;
    }

    private async Task LoadInBackgroundAsync(string path, Func<string, bool> load)
    {
        var version = ++_loadVersion;
        var ok = await Task.Run(() => load(path));
        // 解码期间控件可能已经移出界面或换了图片
        if (!ok || version != _loadVersion || !_isAttached || SourcePath != path)
            return;

        RenderSource();
    }

    private static Bitmap? GetStaticBitmap(string sourcePath)
    {
        return StaticBitmapCache
            .GetOrAdd(sourcePath, static path => new Lazy<Bitmap?>(() => LoadStaticBitmap(path)))
            .Value;
    }

    private static Bitmap? LoadStaticBitmap(string sourcePath)
    {
        try
        {
            using var stream = ArchiveFile.OpenRead(sourcePath);
            return new Bitmap(stream);
        }
        catch
        {
            StaticBitmapCache.TryRemove(sourcePath, out _);
            return null;
        }
    }

    private static ApngAnimation? GetApngAnimation(string sourcePath)
    {
        return ApngCache
            .GetOrAdd(sourcePath, static path => new Lazy<ApngAnimation?>(() => LoadApngAnimation(path)))
            .Value;
    }

    private static ApngAnimation? LoadApngAnimation(string sourcePath)
    {
        try
        {
            return ApngAnimation.Load(sourcePath);
        }
        catch
        {
            ApngCache.TryRemove(sourcePath, out _);
            return null;
        }
    }

    private static bool IsApngAsset(string sourcePath)
    {
        return sourcePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
               sourcePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                   .Contains("apng", StringComparer.OrdinalIgnoreCase);
    }

    private static async Task PlayApngAsync(Image image, ApngAnimation animation, CancellationToken cancellationToken)
    {
        var frameIndex = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var frame = animation.Frames[frameIndex];
            try
            {
                await Task.Delay(frame.Delay, cancellationToken);
                frameIndex = (frameIndex + 1) % animation.Frames.Count;
                var nextFrame = animation.Frames[frameIndex];
                await Dispatcher.UIThread.InvokeAsync(
                    () => image.Source = nextFrame.Bitmap,
                    DispatcherPriority.Render,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
