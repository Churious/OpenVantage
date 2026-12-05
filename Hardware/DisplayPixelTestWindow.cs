using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenVantage.Hardware;

public sealed class DisplayPixelTestWindow : Window
{
    private static readonly System.Windows.Media.Brush[] Colors = [System.Windows.Media.Brushes.Red, System.Windows.Media.Brushes.Lime, System.Windows.Media.Brushes.Blue, System.Windows.Media.Brushes.White, System.Windows.Media.Brushes.Black];
    private int _index;

    public DisplayPixelTestWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Normal;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        Topmost = true;
        ShowInTaskbar = false;
        Focusable = true;
        Background = Colors[0];
        Loaded += (_, _) => Focus();
        KeyDown += OnKeyDown;
        MouseLeftButtonDown += (_, _) => Advance();
    }

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Space) Advance();
    }

    private void Advance()
    {
        _index = (_index + 1) % Colors.Length;
        Background = Colors[_index];
    }
}
