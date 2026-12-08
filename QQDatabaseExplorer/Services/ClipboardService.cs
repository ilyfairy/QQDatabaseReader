using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using QQDatabaseExplorer.Controls;
using QQDatabaseExplorer.Models;
using QQDatabaseExplorer.Utilities;
using QQDatabaseReader.Archives;

namespace QQDatabaseExplorer.Services;

public class ClipboardService : IClipboardService
{
    private static readonly DataFormat<byte[]> HtmlDataFormat = DataFormat.CreateBytesPlatformFormat("HTML Format");
    private static readonly DataFormat<byte[]> TextHtmlDataFormat = DataFormat.CreateBytesPlatformFormat("text/html");
    private static readonly DataFormat<byte[]> QQRichEditDataFormat = DataFormat.CreateBytesPlatformFormat("QQ_Unicode_RichEdit_Format");
    private static readonly DataFormat<byte[]> QQMultiMsgRichEditDataFormat = DataFormat.CreateBytesPlatformFormat("QQ_MultiMsg_RichEdit_Format");
    private static readonly DataFormat<byte[]> PreferredDropEffectDataFormat = DataFormat.CreateBytesPlatformFormat("Preferred DropEffect");
    private static readonly byte[] CopyDropEffectBytes = [1, 0, 0, 0];

    private IClipboard? _cachedClipboard;

    public async Task SetTextAsync(string text)
    {
        var clipboard = GetClipboard();
        if (clipboard is not null)
            await clipboard.SetTextAsync(text);
    }

    public async Task SetMessagePayloadAsync(Control owner, MessageCopyPayload payload)
    {
        if (!payload.HasContent)
            return;

        if (payload.SingleLocalImagePath is { } singleImagePath)
        {
            await SetImageAsync(owner, singleImagePath);
            return;
        }

        if (payload.SingleLocalFilePath is { } singleFilePath)
        {
            await SetFileAsync(owner, singleFilePath);
            return;
        }

        var clipboard = GetClipboard(owner);
        if (clipboard is null)
        {
            await SetTextAsync(payload.PlainText);
            return;
        }

        var transfer = new DataTransfer();
        var item = new DataTransferItem();
        item.Set(HtmlDataFormat, CreateClipboardHtml(payload.Html));
        item.Set(TextHtmlDataFormat, Encoding.UTF8.GetBytes(payload.Html));
        item.Set(DataFormat.Text, payload.PlainText);
        if (payload.QQRichEditBytes is { Length: > 0 } qqRichEditBytes)
        {
            item.Set(QQRichEditDataFormat, qqRichEditBytes);
        }

        transfer.Add(item);

        await clipboard.SetDataAsync(transfer);
        await clipboard.FlushAsync();
    }

    public async Task SetMessageBatchPayloadAsync(Control owner, MessageBatchCopyPayload payload)
    {
        if (!payload.HasContent)
            return;

        var clipboard = GetClipboard(owner);
        if (clipboard is null)
        {
            await SetTextAsync(payload.PlainText);
            return;
        }

        var transfer = new DataTransfer();
        var item = new DataTransferItem();
        item.Set(HtmlDataFormat, CreateClipboardHtml(payload.HtmlFragment));
        item.Set(TextHtmlDataFormat, Encoding.UTF8.GetBytes(payload.HtmlDocument));
        item.Set(DataFormat.Text, payload.PlainText);
        if (payload.QQMultiMsgBytes is { Length: > 0 } qqMultiMsgBytes)
        {
            item.Set(QQMultiMsgRichEditDataFormat, qqMultiMsgBytes);
        }

        transfer.Add(item);

        await clipboard.SetDataAsync(transfer);
        await clipboard.FlushAsync();
    }

    public async Task SetImageAsync(Control owner, string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !ArchiveFile.Exists(imagePath))
            return;

        // 位图只能放静态的第一帧, 动图粘贴出来就不动了. GIF 改为放一个真正的 .gif 文件,
        // 附带 "GIF" 原始数据和引用它的 HTML; QQ, 微信和文件夹粘贴到的都是原来的动图
        // 和 QQ 自己复制表情时一样: QQ 富文本 (粘贴到 QQ 时优先用它, 保持动图), HTML, 文件, 首帧位图
        if (await Task.Run(() => TryWriteGifForClipboard(imagePath)) is { } gif)
        {
            var formats = new List<(string Format, byte[] Data)>
            {
                ("QQ_Unicode_RichEdit_Format", CreateQQRichEditImage(gif.Path)),
                ("HTML Format", CreateClipboardHtml($"<img src=\"{new Uri(gif.Path).AbsoluteUri}\">")),
                ("GIF", gif.Bytes),
            };
            if (await Task.Run(() => TryCreateDib(gif.Bytes)) is { } dib)
                formats.Add(("#8", dib));

            if (ClipboardFileWriter.TrySetFile(gif.Path, formats))
                return;
        }

        if (TopLevel.GetTopLevel(owner) is not { } topLevel ||
            topLevel.Clipboard is not { } clipboard)
        {
            return;
        }

        var transfer = new DataTransfer();
        var item = new DataTransferItem();

        item.Set(DataFormat.Bitmap, () => TryCreateBitmap(imagePath));
        transfer.Add(item);

        await clipboard.SetDataAsync(transfer);
        await clipboard.FlushAsync();
    }

    public async Task SetFileAsync(Control owner, string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !ArchiveFile.Exists(filePath))
            return;

        // 剪贴板里只能放真实文件, 归档里的文件先解到临时目录
        filePath = ArchiveFile.GetLocalPath(filePath);
        if (ClipboardFileWriter.TrySetFile(filePath))
            return;

        if (TopLevel.GetTopLevel(owner) is not { } topLevel ||
            topLevel.Clipboard is not { } clipboard ||
            await topLevel.StorageProvider.TryGetFileFromPathAsync(filePath) is not { } storageFile)
        {
            return;
        }

        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.CreateFile(storageFile));

        var item = new DataTransferItem();
        item.Set(PreferredDropEffectDataFormat, CopyDropEffectBytes);
        transfer.Add(item);

        await clipboard.SetDataAsync(transfer);
        await clipboard.FlushAsync();
    }

    private IClipboard? GetClipboard(Control owner)
    {
        return TopLevel.GetTopLevel(owner)?.Clipboard ?? GetClipboard();
    }

    private IClipboard? GetClipboard()
    {
        if (_cachedClipboard is not null)
            return _cachedClipboard;

        var window = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow
            : null;

        if (window is null) return null;

        var clipboard = TopLevel.GetTopLevel(window)?.Clipboard;
        if (clipboard is not null)
            _cachedClipboard = clipboard;

        return clipboard;
    }

    /// <summary>
    /// 图片是 GIF (包括加密存放的商城表情动图) 时, 解出原始数据写到临时目录的 .gif 文件;
    /// QQ 存的动图常常没有扩展名或叫 .jpg, 粘贴到别处要有正确的扩展名才认得出是动图
    /// </summary>
    private static (string Path, byte[] Bytes)? TryWriteGifForClipboard(string imagePath)
    {
        try
        {
            if (!OperatingSystem.IsWindows() ||
                (!LocalImageFile.IsGifImage(imagePath) && !LocalImageFile.IsMarketFaceEncodedGifImage(imagePath)))
            {
                return null;
            }

            var bytes = LocalImageFile.ReadDisplayBytes(imagePath);
            if (bytes.Length < 6 || bytes[0] != (byte)'G' || bytes[1] != (byte)'I' || bytes[2] != (byte)'F')
                return null;

            var directory = Path.Combine(Path.GetTempPath(), "QQDatabaseExplorer", "Clipboard");
            Directory.CreateDirectory(directory);
            var name = Path.GetFileNameWithoutExtension(imagePath);
            if (string.IsNullOrWhiteSpace(name))
                name = "image";
            var path = Path.Combine(directory, name + ".gif");
            File.WriteAllBytes(path, bytes);
            return (path, bytes);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] CreateQQRichEditImage(string imagePath)
    {
        return Encoding.UTF8.GetBytes(
            "<QQRichEditFormat><Info version=\"1001\"></Info><EditElement type=\"1\" filepath=\"" +
            System.Net.WebUtility.HtmlEncode(imagePath) +
            "\" shortcut=\"\"></EditElement></QQRichEditFormat> ");
    }

    /// <summary>
    /// 动图第一帧转成 CF_DIB (32 位, 自下而上), 给画图, Word 这类只认位图的程序.
    /// 透明的地方垫白底, 不然 BI_RGB 不看透明度, 会显示成黑色
    /// </summary>
    private static byte[]? TryCreateDib(byte[] imageBytes)
    {
        try
        {
            using var stream = new MemoryStream(imageBytes, writable: false);
            using var bitmap = new Bitmap(stream);
            var width = bitmap.PixelSize.Width;
            var height = bitmap.PixelSize.Height;
            if (width <= 0 || height <= 0 || (long)width * height > 64L * 1024 * 1024)
                return null;

            var stride = width * 4;
            var pixels = new byte[stride * height];
            unsafe
            {
                fixed (byte* pointer = pixels)
                    bitmap.CopyPixels(new PixelRect(0, 0, width, height), (IntPtr)pointer, pixels.Length, stride);
            }

            var isRgba = bitmap.Format == Avalonia.Platform.PixelFormats.Rgba8888;
            var premultiplied = bitmap.AlphaFormat == Avalonia.Platform.AlphaFormat.Premul;
            var dib = new byte[40 + pixels.Length];
            BitConverter.TryWriteBytes(dib.AsSpan(0), 40);
            BitConverter.TryWriteBytes(dib.AsSpan(4), width);
            BitConverter.TryWriteBytes(dib.AsSpan(8), height);
            BitConverter.TryWriteBytes(dib.AsSpan(12), (short)1);
            BitConverter.TryWriteBytes(dib.AsSpan(14), (short)32);
            BitConverter.TryWriteBytes(dib.AsSpan(20), pixels.Length);
            for (var y = 0; y < height; y++)
            {
                var source = y * stride;
                var target = 40 + (height - 1 - y) * stride;
                for (var x = 0; x < width; x++, source += 4, target += 4)
                {
                    var alpha = pixels[source + 3];
                    var r = pixels[source + (isRgba ? 0 : 2)];
                    var g = pixels[source + 1];
                    var b = pixels[source + (isRgba ? 2 : 0)];
                    dib[target] = OverWhite(b, alpha, premultiplied);
                    dib[target + 1] = OverWhite(g, alpha, premultiplied);
                    dib[target + 2] = OverWhite(r, alpha, premultiplied);
                    dib[target + 3] = 255;
                }
            }

            return dib;
        }
        catch
        {
            return null;
        }

        static byte OverWhite(byte channel, byte alpha, bool premultiplied) =>
            (byte)Math.Min(255, (premultiplied ? channel : channel * alpha / 255) + 255 - alpha);
    }

    private static Bitmap? TryCreateBitmap(string imagePath)
    {
        try
        {
            using var stream = LocalImageFile.OpenDisplayStream(imagePath);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] CreateClipboardHtml(string fragment)
    {
        const string startMarker = "<!--StartFragment-->";
        const string endMarker = "<!--EndFragment-->";
        const string headerTemplate =
            "Version:0.9\r\n" +
            "StartHTML:0000000000\r\n" +
            "EndHTML:0000000000\r\n" +
            "StartFragment:0000000000\r\n" +
            "EndFragment:0000000000\r\n";

        var htmlPrefix = $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head><body>{startMarker}";
        var htmlSuffix = $"{endMarker}</body></html>";
        var html = htmlPrefix + fragment + htmlSuffix;

        var startHtml = Encoding.UTF8.GetByteCount(headerTemplate);
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(htmlPrefix);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = startHtml + Encoding.UTF8.GetByteCount(html);

        var header =
            "Version:0.9\r\n" +
            $"StartHTML:{startHtml:0000000000}\r\n" +
            $"EndHTML:{endHtml:0000000000}\r\n" +
            $"StartFragment:{startFragment:0000000000}\r\n" +
            $"EndFragment:{endFragment:0000000000}\r\n";

        return Encoding.UTF8.GetBytes(header + html);
    }
}
