using Avalonia.Controls;
using Avalonia.Input;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>Icons for XAML ({x:Static v:Icons.Back}).</summary>
public static class Icons
{
    public static TagIcon Back => UiIcons.Back;
    public static TagIcon Forward => UiIcons.Forward;
    public static TagIcon Up => UiIcons.Up;
    public static TagIcon Refresh => UiIcons.Refresh;
    public static TagIcon Search => UiIcons.Search;
}

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Mouse back/forward buttons
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (DataContext is not MainViewModel vm) return;
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsXButton1Pressed) vm.BackCommand.Execute(null);
            else if (props.IsXButton2Pressed) vm.ForwardCommand.Execute(null);
        }, handledEventsToo: true);
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (List.SelectedItem is ItemRow row) Vm?.Open(row);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.Key == Key.Enter && List.SelectedItem is ItemRow row) { vm.Open(row); e.Handled = true; }
        else if (e.Key == Key.Back) { vm.UpCommand.Execute(null); e.Handled = true; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Vm is not { } vm || e.Handled) return;
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var cmd = e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if ((alt && e.Key == Key.Left) || (cmd && e.Key == Key.OemOpenBrackets)) { vm.BackCommand.Execute(null); e.Handled = true; }
        else if ((alt && e.Key == Key.Right) || (cmd && e.Key == Key.OemCloseBrackets)) { vm.ForwardCommand.Execute(null); e.Handled = true; }
        else if ((alt && e.Key == Key.Up) || (cmd && e.Key == Key.Up)) { vm.UpCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.F5) { vm.RefreshCommand.Execute(null); e.Handled = true; }
    }
}
