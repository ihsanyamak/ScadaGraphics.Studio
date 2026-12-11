using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ScadaGraphics.Studio.ViewModels;
using ScadaGraphics.Studio.Views;

namespace ScadaGraphics.Studio;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainWindowViewModel();
            desktop.MainWindow = new MainWindow
            {
                DataContext = vm
            };

            if (desktop.Args is { Length: > 0 })
            {
                var fileArgs = desktop.Args.Where(File.Exists).ToList();
                if (fileArgs.Count > 0)
                    vm.ImportExternalFiles(fileArgs);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
