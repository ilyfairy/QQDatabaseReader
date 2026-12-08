using System;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Material3Expressive.Components;
using Material3Expressive.Foundation.Overlays;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class SettingsTab : UserControl
{
    /// <summary>放在行下方 (放不下时在上方), 右边缘对齐, 让菜单看起来从值的位置展开</summary>
    private static readonly MenuAnchorPosition BelowEnd = MenuAnchorPosition.Custom(
        static s => [s.AnchorBounds.Right - s.MenuSize.Width, s.AnchorBounds.X, 0],
        static s => [s.AnchorBounds.Bottom, s.AnchorBounds.Y - s.MenuSize.Height, s.WindowSize.Height - s.MenuSize.Height]);

    public SettingsTab(SettingsTabViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        VariantMenu.AnchorPosition = BelowEnd;
        ActualThemeVariantChanged += (_, _) => SyncDarkClass();
        SyncDarkClass();
    }

    public SettingsTab()
    {
        InitializeComponent();
    }

    private SettingsTabViewModel? ViewModel => DataContext as SettingsTabViewModel;

    /// <summary>深色模式下行用另一种容器色, 见 Styles/Settings.axaml</summary>
    private void SyncDarkClass() => Pane.Classes.Set("dark", ActualThemeVariant == ThemeVariant.Dark);

    /// <summary>色板是单选: 只处理选中请求, 再点已选中的色板不会取消</summary>
    private void Swatch_CheckedChangeRequested(object? sender, IconCheckedChangeEventArgs e)
    {
        if (e.Value && sender is Control { DataContext: ThemeSeedOption seed })
            ViewModel?.SelectSeedCommand.Execute(seed);
    }

    /// <summary>
    /// ToggleButton 点击时会先自己翻转, 再点一次已选中的按钮会变成未选中. 这里保持被点的按钮选中,
    /// 用 SetCurrentValue 不会顶掉绑定, 其余按钮随后由绑定改成未选中
    /// </summary>
    private void ThemeModeButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton button)
            button.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
    }

    private void TimeRow_CheckedChangeRequested(object? sender, ListItemCheckedChangeEventArgs e)
    {
        if (ViewModel is { } viewModel)
            viewModel.AlwaysShowMessageTime = e.Value;
    }

    private void MentionRow_CheckedChangeRequested(object? sender, ListItemCheckedChangeEventArgs e)
    {
        if (ViewModel is { } viewModel)
            viewModel.HighlightMentions = e.Value;
    }

    private void VariantRow_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;

        VariantMenu.Items.Clear();
        foreach (var option in viewModel.Variants)
        {
            // 菜单只放名字, 所选风格的说明显示在行里
            var item = new SelectableDropdownMenuItem
            {
                Content = option.Name,
                IsSelected = option.IsSelected,
            };
            item.Click += (_, _) =>
            {
                VariantMenu.IsOpen = false;
                viewModel.SelectVariantCommand.Execute(option);
            };
            VariantMenu.Items.Add(item);
        }

        VariantMenu.PlacementTarget = VariantRow;
        VariantMenu.IsOpen = true;
    }

    private void VariantMenu_DismissRequested(object? sender, DismissRequestedEventArgs e)
    {
        VariantMenu.IsOpen = false;
    }

    private async void ProjectRow_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            await launcher.LaunchUriAsync(new Uri(SettingsTabViewModel.ProjectUrl));
    }
}
