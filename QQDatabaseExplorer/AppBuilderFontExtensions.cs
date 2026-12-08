using Avalonia;
using Avalonia.Media;

using QQDatabaseExplorer.Fonts;

namespace QQDatabaseExplorer;

public static class AppBuilderFontExtensions
{
    /// <summary>
    /// Material 主题设的字体是 Roboto, 它没有中文字形和 emoji. 不固定回退字体的话, 每段文字都要逐字向系统
    /// 查询字体, 在 Medium 字重下第一个中文字会拿到更粗的字体
    /// </summary>
    public static FontManagerOptions FontFallbacks { get; } = new()
    {
        FontFallbacks =
        [
            new FontFallback { FontFamily = new FontFamily("Microsoft YaHei UI") },
            new FontFallback { FontFamily = new FontFamily("PingFang SC") },
            new FontFallback { FontFamily = new FontFamily("Noto Sans SC") },
            new FontFallback { FontFamily = new FontFamily("Noto Sans CJK SC") },
            new FontFallback { FontFamily = new FontFamily("Segoe UI Emoji") },
            new FontFallback { FontFamily = new FontFamily("fonts:QQDatabaseExplorerEmoji#Noto Color Emoji") },
        ],
    };

    public static AppBuilder WithQQDatabaseExplorerFonts(this AppBuilder appBuilder)
    {
        return appBuilder.ConfigureFonts(fontManager =>
        {
            fontManager.AddFontCollection(new EmojiFontCollection());
        });
    }
}
