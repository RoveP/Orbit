using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orbit.Services;

namespace Orbit.Views;

/// <summary>Lists the folder rules (all, or those on one folder): turn them on and off, edit, delete, make new ones.</summary>
public partial class RulesDialog : Window
{
    private string? _folder;

    private RulesDialog(Window owner, string? folder)
    {
        InitializeComponent();
        Owner = owner;
        _folder = folder;
        Fill();
    }

    private void Fill()
    {
        List.Children.Clear();
        var rules = _folder == null ? Rules.All.ToList() : Rules.For(_folder).Concat(Rules.On(_folder)).Distinct().ToList();
        Heading.Text = _folder == null ? "Rules" : "Rules for " + Rules.FolderName(_folder);
        ShowAllButton.Visibility = _folder != null && Rules.All.Count > rules.Count ? Visibility.Visible : Visibility.Collapsed;
        if (rules.Count == 0)
        {
            List.Children.Add(new TextBlock
            {
                Text = _folder == null ? "No rules yet." : "No rules here yet.", Margin = new Thickness(10, 10, 10, 10),
                Foreground = (Brush)FindResource("TextFillColorTertiaryBrush"),
            });
            return;
        }
        foreach (var r in rules)
        {
            var row = new DockPanel { Margin = new Thickness(6, 4, 4, 4) };
            var delete = new Button { Content = "\uE74D", FontFamily = (FontFamily)FindResource("IconFont"), Style = (Style)FindResource("IconButton"), ToolTip = "Delete this rule", Width = 30, Height = 30 };
            delete.Click += (_, _) =>
            {
                if (MessageBox.Show(this, "Delete this rule? Values it already gave stay.\n\n" + Rules.Describe(r), "Delete rule",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                Rules.Delete(r.Id);
                Fill();
            };
            var edit = new Button { Content = "\uE70F", FontFamily = (FontFamily)FindResource("IconFont"), Style = (Style)FindResource("IconButton"), ToolTip = "Edit this rule", Width = 30, Height = 30 };
            edit.Click += (_, _) => { if (RuleDialog.Edit(this, r)) Fill(); };
            DockPanel.SetDock(delete, Dock.Right);
            DockPanel.SetDock(edit, Dock.Right);
            row.Children.Add(delete);
            row.Children.Add(edit);
            var on = new CheckBox { IsChecked = r.Enabled, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 4, 0), MinWidth = 0, ToolTip = "On" };
            on.Click += (_, _) => { Rules.Update(r with { Enabled = on.IsChecked == true }); Fill(); };
            row.Children.Add(on);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Opacity = r.Enabled ? 1 : 0.5 };
            text.Children.Add(new TextBlock { Text = Rules.Describe(r), TextWrapping = TextWrapping.Wrap, FontSize = 13 });
            text.Children.Add(new TextBlock { Text = r.Folder, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)FindResource("TextFillColorTertiaryBrush"), Margin = new Thickness(0, 2, 0, 0) });
            row.Children.Add(text);
            List.Children.Add(row);
        }
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (RuleDialog.Create(this, _folder) != null) Fill();
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        _folder = null;
        Fill();
    }

    /// <summary>For screenshots: the list, not shown modally.</summary>
    internal static Window ForScreenshot(Window owner) => new RulesDialog(owner, null);

    /// <summary>Shows the rules (for a folder, if given; a folder without any opens straight to a new rule).</summary>
    public static void Show(Window owner, string? folder)
    {
        if (folder != null && Rules.For(folder).Count == 0 && Rules.On(folder).Count == 0)
        {
            RuleDialog.Create(owner, folder);
            return;
        }
        new RulesDialog(owner, folder).ShowDialog();
    }
}
