using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Thickness = System.Windows.Thickness;
using FontFamily = System.Windows.Media.FontFamily;

namespace OpenVantage.Hardware;

public enum BiosUpdateDialogChoice { Cancel, OpenInstaller, OpenFolder }

public sealed class BiosUpdateDialog : Window
{
    private BiosUpdateDialogChoice _choice;

    private BiosUpdateDialog(string warning)
    {
        Title = "BIOS 업데이트";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Malgun Gothic");
        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = warning, FontWeight = FontWeights.SemiBold, FontSize = 16, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(new TextBlock { Text = "공식 설치 프로그램을 대화형으로 엽니다. 자동 또는 무인 BIOS 업데이트는 실행하지 않습니다.", Margin = new Thickness(0, 12, 0, 20), TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var open = new Button { Content = "공식 업데이터 열기", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        open.Click += (_, _) => { _choice = BiosUpdateDialogChoice.OpenInstaller; DialogResult = true; };
        var folder = new Button { Content = "폴더 열기", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        folder.Click += (_, _) => { _choice = BiosUpdateDialogChoice.OpenFolder; DialogResult = true; };
        var cancel = new Button { Content = "취소", Padding = new Thickness(12, 7, 12, 7), IsCancel = true };
        buttons.Children.Add(open);
        buttons.Children.Add(folder);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;
    }

    public static BiosUpdateDialogChoice Show(Window owner, string warning)
    {
        var dialog = new BiosUpdateDialog(warning) { Owner = owner };
        _ = dialog.ShowDialog();
        return dialog._choice;
    }
}
