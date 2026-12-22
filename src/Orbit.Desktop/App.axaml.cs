using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Orbit.Core;
using Orbit.Desktop.Services;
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
            var services = AppServices.Current = new AppServices(new TagStore(), AppSettings.Load());
            services.StartWatching();
            services.Rules = new Services.Rules.RulesEngine(services);
            services.Rules.Start();
            var vm = new MainViewModel(services);
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) => services.Dispose();
            vm.RestoreSession();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
