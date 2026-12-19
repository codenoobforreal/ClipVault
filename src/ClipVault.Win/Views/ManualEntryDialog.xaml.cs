using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace ClipVault.Win.Views;

public sealed partial class ManualEntryDialog : Window
{
    private ManualEntryInput? _result;

    public ManualEntryDialog() => InitializeComponent();

    private void OnCreateClick(object sender, RoutedEventArgs e) => Submit();
    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => args.Handled = Submit();
    private void OnEscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => DialogUtil.CloseHandled(this, args);

    private bool Submit()
    {
        _result = new ManualEntryInput(
            CodeBox.Text ?? "",
            TitleBox.Text ?? "",
            ActorsBox.Text ?? "",
            DirectorsBox.Text ?? "",
            CategoriesBox.Text ?? "");
        Close();
        return true;
    }

    public static Task<ManualEntryInput?> ShowAsync(nint ownerHwnd) =>
        DialogUtil.ShowModalAsync<ManualEntryDialog, ManualEntryInput?>(ownerHwnd, () => new ManualEntryDialog(),
            dlg => dlg._result, null, 560, 500, "manual entry dialog");
}
