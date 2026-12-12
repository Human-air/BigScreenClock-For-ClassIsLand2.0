using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace EveningSelfStudyClock.Views;

/// <summary>输入密码的小窗：只负责收集一次输入，校验交给调用方。</summary>
public partial class PasswordPromptWindow : Window
{
    public string Password => InputBox.Text ?? "";

    public PasswordPromptWindow()
    {
        InitializeComponent();
        Opened += (_, _) => InputBox.Focus();
    }

    public PasswordPromptWindow(string prompt) : this()
    {
        PromptTextBlock.Text = prompt;
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void InputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Close(true);
    }
}
