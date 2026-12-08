using System;

using Avalonia;
using Avalonia.Rendering.Composition;
using MaterialSymbols.Avalonia;
using MaterialTypography.Roboto;

namespace QQDatabaseExplorer.Desktop;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new CompositionOptions
            {
                UseRegionDirtyRectClipping = true,
            })
            .With(new Win32PlatformOptions
            {
                RenderingMode =
                [
                    Win32RenderingMode.AngleEgl,
                    Win32RenderingMode.Software,
                ],
                CompositionMode =
                [
                    Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition,
                    Win32CompositionMode.RedirectionSurface,
                ],
            })
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithRobotoFont()
            .UseRoundedSymbols()
            .With(AppBuilderFontExtensions.FontFallbacks)
            .WithQQDatabaseExplorerFonts()
            .LogToTrace();
}
