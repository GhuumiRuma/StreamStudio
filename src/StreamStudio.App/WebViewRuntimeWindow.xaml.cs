using System.Diagnostics;
using System.Windows;

namespace StreamStudio.App;

public sealed partial class WebViewRuntimeWindow : Window
{
    public WebViewRuntimeWindow() => InitializeComponent();

    private void Download_Click(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true })?.Dispose();
    // Closing the window quits through the normal path, so everything Stream Studio started closes too.
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
