using Avalonia.Controls;
using Avalonia.Input;
using ComposeAnimation;
using Microsoft.Extensions.DependencyInjection;
using QQDatabaseExplorer.Services;
using QQDatabaseExplorer.Utilities;
using QQDatabaseExplorer.ViewModels;

namespace QQDatabaseExplorer.Views;

public partial class ProtobufAnalyzerDialog : Window
{
    private readonly ProtobufAnalyzerDialogViewModel _viewModel;
    private readonly IClipboardService _clipboard;

    public ProtobufAnalyzerDialog() : this(
        new ProtobufAnalyzerDialogViewModel(),
        null!)
    {
    }

    public ProtobufAnalyzerDialog(
        ProtobufAnalyzerDialogViewModel viewModel,
        IClipboardService clipboard)
    {
        AnimationScope.Initialize(this);
        DataContext = viewModel;
        _viewModel = viewModel;
        _clipboard = clipboard ?? App.Host.Services.GetRequiredService<IClipboardService>();
        InitializeComponent();

        KeyDown += OnKeyDown;
    }

    public void LoadProtobuf(string? base64)
    {
        if (!string.IsNullOrEmpty(base64))
            _viewModel.LoadFromBase64(base64);
    }

    public void LoadProtobufHex(string? hex)
    {
        if (!string.IsNullOrEmpty(hex))
            _viewModel.LoadFromHex(hex);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
        }
    }

    private void FieldTreeNode_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: ProtobufFieldNode node } owner)
            return;

        var value = node.CopyValue ?? node.DecodedValue;
        var copyValueMenuItem = new MenuItem
        {
            Header = "复制值",
            IsEnabled = !string.IsNullOrEmpty(value),
        };

        copyValueMenuItem.Click += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(value))
                await _clipboard.SetTextAsync(value);
        };

        var contextMenu = new ContextMenu
        {
            ItemsSource = new Control[] { copyValueMenuItem },
        };

        ContextMenuHelper.Open(owner, contextMenu);
        e.Handled = true;
    }
}
