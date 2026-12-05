using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenVantage.Hardware;

public sealed class KeyboardTestWindow : Window
{
    private readonly TextBlock _keyName;
    private readonly TextBlock _keyCode;

    public KeyboardTestWindow()
    {
        Title = "Keyboard Test";
        Width = 360;
        Height = 190;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = System.Windows.SystemColors.WindowBrush;
        var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = "Keyboard input", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) });
        _keyName = new TextBlock { Text = "Press any key", FontSize = 16, Margin = new Thickness(0, 0, 0, 6) };
        _keyCode = new TextBlock { Text = "Virtual key: —", Opacity = 0.75 };
        panel.Children.Add(_keyName);
        panel.Children.Add(_keyCode);
        Content = panel;
        Loaded += (_, _) => Focus();
        PreviewKeyDown += (_, e) =>
        {
            _keyName.Text = e.Key == Key.System ? e.SystemKey.ToString() : e.Key.ToString();
            _keyCode.Text = $"Virtual key: 0x{KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key):X2}";
            e.Handled = true;
        };
    }
}
