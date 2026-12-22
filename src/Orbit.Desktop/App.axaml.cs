using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Orbit.Core;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views;

namespace Orbit.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var store = new TagStore();
            var vm = new MainViewModel(store);
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) => store.Dispose();
            vm.Navigate(vm.StartLocation());
        }
        base.OnFrameworkInitializationCompleted();
    }
}
