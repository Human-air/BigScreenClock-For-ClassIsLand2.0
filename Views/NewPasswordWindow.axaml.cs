using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EveningSelfStudyClock.Views;

/// <summary>两步式改密码的第二步：只收集"新密码 + 再输一次"，长度与一致性在这里初筛。</summary>
public partial class NewPasswordWindow : Window
{
    public string NewPassword => NewBox.Text ?? "";

    public NewPasswordWindow()
    {
        InitializeComponent();
        Opened += (_, _) => NewBox.Focus();
    }

    private void Ok_Click(object? sender, RoutedEventArgs e)
    {
        if (NewPassword.Length < 4 || NewPassword != (ConfirmBox.Text ?? ""))
        {
            ErrorText.IsVisible = true;
            ConfirmBox.Text = "";
            ConfirmBox.Focus();
            return;
        }
        Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
