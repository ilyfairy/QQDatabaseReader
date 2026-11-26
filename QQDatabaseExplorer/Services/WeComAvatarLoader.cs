using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using QQDatabaseExplorer.Controls;

namespace QQDatabaseExplorer.Services;

/// <summary>
/// 企业微信头像：优先用账号 Avator 目录里的缓存和库里保存的会话头像，没有时才按网络地址下载；
/// “wecom-avatar:group” 等没有头像的会话画一个占位图。
/// </summary>
internal static class WeComAvatarLoader
{
    private const string Scheme = "wecom-avatar:";
    private const string StoredPrefix = Scheme + "//";

    private static int _registered;

    public static void Register(QQDatabaseService databaseService)
    {
        if (System.Threading.Interlocked.Exchange(ref _registered, 1) == 0)
            AvatarImage.RegisterSourceLoader(url => Load(databaseService, url));
    }

    private static Task<IImage?>? Load(QQDatabaseService databaseService, string url)
    {
        if (url.StartsWith(Scheme, StringComparison.Ordinal) && !url.StartsWith(StoredPrefix, StringComparison.Ordinal))
            return Task.FromResult<IImage?>(CreatePlaceholder(url[Scheme.Length..]));

        foreach (var reader in databaseService.WeComMessageDatabases)
        {
            if (reader.TryGetAvatar(url, out var file, out var image))
                return Task.Run(() => LoadBitmap(file, image));
        }
        // 库里保存的头像只能从对应账号读取，账号已关闭时不再联网尝试。
        return url.StartsWith(Scheme, StringComparison.Ordinal) ? Task.FromResult<IImage?>(null) : null;
    }

    private static IImage? LoadBitmap(string? file, byte[]? image)
    {
        try
        {
            using Stream stream = file is not null ? File.OpenRead(file) : new MemoryStream(image!);
            return new Bitmap(stream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static IImage CreatePlaceholder(string kind)
    {
        var drawing = new DrawingGroup();
        void Shape(string color, string path) => drawing.Children.Add(new GeometryDrawing
        {
            Brush = new SolidColorBrush(Color.Parse(color)),
            Geometry = StreamGeometry.Parse(path),
        });

        var background = kind == "file-transfer" ? "#18B94A" : kind == "system" ? "#8A94A6" : "#5595E5";
        Shape(background, "M12,0 H52 Q64,0 64,12 V52 Q64,64 52,64 H12 Q0,64 0,52 V12 Q0,0 12,0 Z");
        switch (kind)
        {
            case "file-transfer":
                Shape("#FFFFFF", "M13,20 Q13,16 17,16 H28 L33,22 H49 Q53,22 53,26 V46 Q53,50 49,50 H17 Q13,50 13,46 Z");
                Shape(background, "M23,30 H35 V25 L47,36 L35,47 V41 H23 Z");
                break;
            case "group":
                Shape("#DDEBFF", "M12,27 A7,7 0 1 0 26,27 A7,7 0 1 0 12,27 M38,27 A7,7 0 1 0 52,27 A7,7 0 1 0 38,27 M7,46 Q7,35 19,35 Q27,35 28,46 Z M36,46 Q37,35 45,35 Q57,35 57,46 Z");
                Shape("#FFFFFF", "M23,22 A9,9 0 1 0 41,22 A9,9 0 1 0 23,22 M17,51 Q17,35 32,35 Q47,35 47,51 Z");
                break;
            default:
                Shape("#FFFFFF", "M22,23 A10,10 0 1 0 42,23 A10,10 0 1 0 22,23 M15,52 Q15,37 32,37 Q49,37 49,52 Z");
                break;
        }
        return new DrawingImage { Drawing = drawing };
    }
}
