using Folio.Windows.Views;
using Microsoft.UI.Xaml;

namespace Folio.Windows;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string? dataDirOverride = null;
        bool openFirst = false;
        var cliArgs = Environment.GetCommandLineArgs();
        for (int i = 1; i < cliArgs.Length; i++)
        {
            if (string.Equals(cliArgs[i], "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < cliArgs.Length)
            {
                dataDirOverride = cliArgs[++i];
            }
            else if (string.Equals(cliArgs[i], "--open-first", StringComparison.OrdinalIgnoreCase))
            {
                openFirst = true;
            }
        }

        _window = new MainWindow(dataDirOverride, openFirst);
        _window.Activate();
    }
}
