using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipVault.Views;

namespace ClipVault.HeadlessTests;

/// <summary>新建条目对话框：真实 XAML 控件收集字段并回传，取消返回 null。</summary>
public sealed class ManualEntryDialogHeadlessTests
{
    [AvaloniaFact]
    public void CreateButtonReturnsFieldValuesAndClosesDialog()
    {
        var dialog = new ManualEntryDialog();
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            dialog.FindControl<TextBox>("CodeBox")!.Text = "NEW-001";
            dialog.FindControl<TextBox>("TitleBox")!.Text = "新条目";
            dialog.FindControl<TextBox>("ActorsBox")!.Text = "演员甲、演员乙";
            dialog.FindControl<TextBox>("DirectorsBox")!.Text = "导演甲";
            dialog.FindControl<TextBox>("CategoriesBox")!.Text = "剧情";

            var create = dialog.FindControl<Button>("CreateButton");
            Assert.NotNull(create);
            create!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var result = dialog.Result;
            Assert.NotNull(result);
            Assert.Equal("NEW-001", result!.Code);
            Assert.Equal("新条目", result.Title);
            Assert.Equal("演员甲、演员乙", result.Actors);
            Assert.Equal("导演甲", result.Directors);
            Assert.Equal("剧情", result.Categories);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void CancelButtonReturnsNullAndClosesDialog()
    {
        var dialog = new ManualEntryDialog();
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            dialog.FindControl<TextBox>("TitleBox")!.Text = "不会创建";
            var cancel = dialog.FindControl<Button>("CancelButton");
            Assert.NotNull(cancel);
            cancel!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Null(dialog.Result);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
        }
    }
}
