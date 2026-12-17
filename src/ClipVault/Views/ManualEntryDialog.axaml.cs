using Avalonia.Controls;
using Avalonia.Interactivity;
using ClipVault.ViewModels;

namespace ClipVault.Views;

/// <summary>新建条目对话框：只收集界面原文，取消时 Result 为 null。</summary>
public partial class ManualEntryDialog : Window
{
    public ManualEntryDialog() => InitializeComponent();

    public ManualEntryInput? Result { get; private set; }

    private void OnCreateClick(object? sender, RoutedEventArgs e)
    {
        Result = new ManualEntryInput(
            CodeBox.Text ?? "",
            TitleBox.Text ?? "",
            ActorsBox.Text ?? "",
            DirectorsBox.Text ?? "",
            CategoriesBox.Text ?? "");
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Result = null;
        Close();
    }
}
