using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit.Services;

/// <summary>
/// Developer aid: with ORBIT_SCREENSHOT=&lt;file.png&gt; the app renders its window to a PNG and exits.
/// ORBIT_SHOT_TAGS=Work,Urgent selects those tags first; ORBIT_SHOT_SELECT=2 selects the first N items.
/// </summary>
internal static class TestHooks
{
    public static void Run(MainWindow win, string file)
    {
        win.ContentRendered += async (_, _) =>
        {
          // Always exit when done, even after an error (logged), so no test window is left open.
          try
          {
            await Task.Delay(1200);
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_GO") is { Length: > 0 } go)
            {
                FindChild<Views.PaneView>(win)!.Tab!.Navigate(ViewModels.Location.Parse(go));
                await Task.Delay(1500);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_ONECOLUMN") == "1")
            {
                App.Settings.TagsInOneColumn = true; // not saved
                AppEvents.RaiseTagsChanged();
                await Task.Delay(300);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_SORTATTR") is { Length: > 0 } sortAttr && App.Tags.FindAttribute(sortAttr) is { } sa)
            {
                FindChild<Views.PaneView>(win)!.Tab?.SortByAttribute(sa.Id);
                await Task.Delay(300);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_FOLD") is { Length: > 0 } fold)
            {
                // Fold these attributes shut in the sidebar, the way the chevron does.
                var sidebar = (ViewModels.SidebarViewModel)win.DataContext;
                foreach (var name in fold.Split(','))
                    if (sidebar.AttributeRows.FirstOrDefault(a => a.Name == name) is { } a) sidebar.ToggleAttribute(a);
                await Task.Delay(300);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_TAGS") is { Length: > 0 } tags)
            {
                var list = (ListBox)win.FindName("TagList");
                foreach (var name in tags.Split(','))
                {
                    object? vm = list.Items.OfType<ViewModels.TagViewModel>().FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || t.FullName.Equals(name, StringComparison.OrdinalIgnoreCase))
                        ?? (object?)list.Items.OfType<ViewModels.AttributeViewModel>().FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (vm != null) list.SelectedItems.Add(vm);
                }
                await Task.Delay(1200);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_TAGTABS") == "1")
            {
                var pv = FindChild<Views.PaneView>(win)!;
                var folder0 = (pv.Tab!.Current as ViewModels.FolderLocation)!.Path;
                var black = App.Tags.FindTag("Black") ?? App.Tags.CreateTag("Black", "black");
                App.Tags.AddTag([Path.Combine(folder0, "budget-2027.xlsx")], black.Id);
                AppEvents.RaiseTagsChanged();
                var work = App.Tags.FindTag("Work")!;
                var urgent = App.Tags.FindTag("Urgent")!;
                pv.Vm!.AddTab(new ViewModels.TagLocation([work.Id], Core.TagMatch.All, []), select: false);
                pv.Vm.AddTab(new ViewModels.TagLocation([work.Id, urgent.Id, black.Id], Core.TagMatch.All, []), select: false);
                pv.Vm.AddTab(new ViewModels.StartLocation(), select: false);
                pv.Vm.AddTab(new ViewModels.HomeLocation(), select: false);
                pv.Vm.AddTab(new ViewModels.FolderLocation(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads"), select: false);
                await Task.Delay(1500);
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("ORBIT_SHOT_SELECT"), out var n))
            {
                var lv = FindChild<ListView>(win);
                for (var i = 0; i < n && lv != null && i < lv.Items.Count; i++) lv.SelectedItems.Add(lv.Items[i]);
                await Task.Delay(300);
            }
            if (Enum.TryParse<ViewModels.GroupBy>(Environment.GetEnvironmentVariable("ORBIT_SHOT_GROUP"), out var grp))
            {
                FindChild<Views.PaneView>(win)!.Tab?.SetGroupBy(grp);
                await Task.Delay(800);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_RULES") is { Length: > 0 } ruleSpec)
            {
                // "C:\x\Inbox|Tags: Work|md,txt|sub;C:\x\Projects|Team: Red": folder, value, optional extensions, "sub" for subfolders.
                foreach (var spec in ruleSpec.Split(';'))
                {
                    var p = spec.Split('|');
                    if (App.Tags.FindTag(p[1]) is not { } v) continue;
                    var exts = p.Length > 2 && p[2].Length > 0 ? p[2].Split(',') : null;
                    Services.Rules.Add(new Core.RuleDef("", p[0], p.Length > 3 && p[3] == "sub", [v.Id], exts));
                }
                FindChild<Views.PaneView>(win)!.Tab!.Refresh();
                await Task.Delay(800);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_ORBITS") is { Length: > 0 } orbitSpec)
            {
                // "Red squad=Squad: Red;UI tests=Feature+Tags: Urgent": Orbits from values (full names) and attributes (any value). Shows the first.
                ViewModels.TagLocation? first = null;
                foreach (var spec in orbitSpec.Split(';'))
                {
                    var parts = spec.Split('=');
                    var items = parts[1].Split('+');
                    var values = items.Select(x => App.Tags.FindTag(x)?.Id).OfType<long>().ToArray();
                    var attrs = items.Select(x => App.Tags.FindAttribute(x)?.Id).OfType<long>().ToArray();
                    var o = Services.Orbits.Create(parts[0], new ViewModels.TagLocation(values, Core.TagMatch.All, [], attrs.Length > 0 ? attrs : null));
                    first ??= Services.Orbits.Resolve(o.Id);
                }
                FindChild<Views.PaneView>(win)!.Tab?.Navigate(first!);
                await Task.Delay(1200);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_GROUPATTR") is { Length: > 0 } groupAttr)
            {
                // One attribute, or several ("Squad,Feature") nested.
                var tab = FindChild<Views.PaneView>(win)!.Tab!;
                foreach (var (name, i) in groupAttr.Split(',').Select((x, i) => (x, i)))
                    if (App.Tags.FindAttribute(name) is { } ga)
                    {
                        if (i == 0) tab.SetGroupBy(ViewModels.GroupBy.Attribute, ga.Id);
                        else tab.ToggleGroupLevel(ga.Id);
                    }
                await Task.Delay(800);
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("ORBIT_SHOT_VIEW"), out var view))
            {
                FindChild<Views.PaneView>(win)!.SetView(view);
                await Task.Delay(2500);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_SELECTNAME") is { Length: > 0 } selName)
            {
                var lv = FindAll<ListView>(win).First(l => l.IsVisible);
                lv.SelectedItems.Clear();
                foreach (var name in selName.Split(','))
                    if (lv.Items.Cast<ViewModels.ItemViewModel>().FirstOrDefault(i => i.Name == name) is { } it) lv.SelectedItems.Add(it);
                await Task.Delay(300);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_TAGFILTER") is { Length: > 0 } tagFilter)
            {
                // Click the "Tags" header the way the mouse does (it sits inside the section's toggle button), then type.
                var header = (TextBlock)win.FindName("TagsHeader");
                header.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                await Task.Delay(300);
                ((TextBox)win.FindName("TagSearchBox")).Text = tagFilter;
                await Task.Delay(300);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_DEFAULTBANNER") == "1")
            {
                // Show the "Make Orbit your file explorer" banners as on a PC where Orbit isn't the default yet.
                foreach (var b in FindAll<Border>(win).Where(b => b.Name == "DefaultBanner")) b.Visibility = Visibility.Visible;
                await Task.Delay(300);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_EXPANDALL") == "1")
            {
                // Press the Attributes section's expand/collapse all button.
                ((Button)win.FindName("ExpandAllButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(400);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_SCROLLTO") is { Length: > 0 } scrollTo)
            {
                // Bring the first text that starts with this to the top of the view (pages taller than the window).
                if (FindAll<TextBlock>(win).FirstOrDefault(t => t.IsVisible && t.Text.StartsWith(scrollTo)) is { } target)
                    target.BringIntoView(new Rect(0, 0, 1, 520));
                await Task.Delay(400);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_SIDEBAREND") == "1")
            {
                ((ScrollViewer)win.FindName("Sidebar")).ScrollToEnd();
                await Task.Delay(300);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_SEARCH") is { Length: > 0 } search)
            {
                // Type into the visible search box, so the screenshot shows the typed text (and the results).
                var box = FindAll<TextBox>(win).First(t => t.Name == "SearchBox" && t.IsVisible);
                box.Focus();
                box.Text = search;
                box.CaretIndex = search.Length;
                await Task.Delay(1500);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_PREVIEW") == "1")
            {
                if (!win.IsPreviewVisible) win.TogglePreview();
                await Task.Delay(2500);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_DUAL") == "1")
            {
                win.ToggleDualPane();
                await Task.Delay(1200);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_SIZES") == "1")
            {
                await FindChild<Views.PaneView>(win)!.CalculateFolderSizes();
                await Task.Delay(500);
            }
            Save((FrameworkElement)win.Content, file);
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_SIDEBARSTATE") == "1")
            {
                // Which sidebar tag rows are selected / focused, and where the sidebar is scrolled.
                var list = (ListBox)win.FindName("TagList");
                var rows = list.Items.Cast<object>().Select((o, i) => (o, c: list.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem))
                    .Select(x => $"{(x.o as ViewModels.TagViewModel)?.FullName ?? (x.o as ViewModels.AttributeViewModel)?.Name} selected={x.c?.IsSelected} focused={x.c?.IsKeyboardFocusWithin} mouse={x.c?.IsMouseOver}");
                File.WriteAllLines(Path.ChangeExtension(file, null) + "-sidebar.txt",
                    rows.Append($"scroll={((ScrollViewer)win.FindName("Sidebar")).VerticalOffset} focus={System.Windows.Input.Keyboard.FocusedElement}"));
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_TAGMENU") == "1")
            {
                // The Tags menu for the selection, as text: "[x]" on all, "[-]" on some, submenus indented.
                var lv = FindAll<ListView>(win).First(l => l.IsVisible);
                var menu = Views.TagMenu.BuildStandalone(win, lv.SelectedItems.Cast<ViewModels.ItemViewModel>().ToList());
                var sb = new System.Text.StringBuilder();
                void Dump(ItemCollection items, string indent)
                {
                    foreach (var o in items)
                    {
                        if (o is not MenuItem mi) { sb.AppendLine(indent + "---"); continue; }
                        var mark = mi.Icon is Panel p && p.Children.OfType<FrameworkElement>().Any(c => c is TextBlock or Border)
                            ? (p.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? (p.Children.OfType<Border>().First().Child as TextBlock)?.Text) == "\uE73E" ? "[x] " : "[-] "
                            : "[ ] ";
                        sb.AppendLine(indent + mark + mi.Header);
                        if (mi.Items.Count > 0) Dump(mi.Items, indent + "    ");
                    }
                }
                Dump(menu.Items, "");
                File.WriteAllText(Path.ChangeExtension(file, null) + "-tagmenu.txt", sb.ToString());
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_DIALOG") is { Length: > 0 } dialogFor)
            {
                // Render the tag dialog: "new" (plain), "value:<attribute>" (a new value) or "attribute".
                Window d = dialogFor switch
                {
                    "orbit" => Views.OrbitDialog.ForScreenshot(win),
                    "rule" => Views.RuleDialog.ForScreenshot(win, FindChild<Views.PaneView>(win)!.Tab!.FolderPath ?? Path.GetTempPath()),
                    "rules" => Views.RulesDialog.ForScreenshot(win),
                    _ => Views.TagDialog.ForScreenshot(win, dialogFor),
                };
                d.Show();
                await Task.Delay(800);
                Save((FrameworkElement)d.Content, Path.ChangeExtension(file, null) + "-dialog.png");
                d.Close();
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_RESTORE") == "1")
            {
                // Restore what ORBIT_SHOT_SELECTNAME selected, then take a second shot ("-after") of the bin.
                FindChild<Views.PaneView>(win)!.RestoreRecycled();
                await Task.Delay(1500);
                Save((FrameworkElement)win.Content, Path.ChangeExtension(file, null) + "-after.png");
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_TOOLTIP") is "1" or "chevron")
            {
                // Open a toolbar button's tooltip the way WPF does (as the button's ToolTip value) and render it.
                // ORBIT_SHOT_TOOLTIP=chevron: an attribute's fold chevron in the sidebar instead.
                FrameworkElement btn = Environment.GetEnvironmentVariable("ORBIT_SHOT_TOOLTIP") == "chevron"
                    ? FindAll<Border>(win).First(b => b.Name == "AttributeChevron")
                    : FindAll<Button>(win).First(b => b.ToolTip as string == "Cut (Ctrl+X)");
                var tt = new ToolTip { Content = btn.ToolTip };
                btn.ToolTip = tt;
                tt.IsOpen = true;
                await Task.Delay(600);
                Save(tt, Path.ChangeExtension(file, ".tooltip.png"));
                File.WriteAllText(Path.ChangeExtension(file, ".tooltip.txt"), tt.FontFamily.Source);
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_PALETTE") is { } pq)
            {
                win.ShowCommandPalette();
                await Task.Delay(400);
                win.OpenPalette!.Match(pq);
                await Task.Delay(400);
                Save((FrameworkElement)win.OpenPalette.Content, Path.ChangeExtension(file, ".palette.png"));
            }
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_MENU") == "1")
            {
                var lv = FindChild<ListView>(win)!;
                var items = lv.SelectedItems.Cast<ViewModels.ItemViewModel>().ToList();
                var menu = Views.TagMenu.BuildStandalone(win, items);
                menu.PlacementTarget = lv;
                menu.IsOpen = true;
                await Task.Delay(800);
                Save(menu, Path.ChangeExtension(file, ".menu.png"));
            }
          }
          catch (Exception ex) { try { File.AppendAllText(App.ErrorLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  screenshot run: {ex}\n\n"); } catch { } }
          finally { Application.Current.Shutdown(); }
        };
    }

    /// <summary>ORBIT_SELFTEST=&lt;report.txt&gt;: drives two windows through tagging, rename, new folder and an external tag change.</summary>
    public static void SelfTest(MainWindow a, string report)
    {
        a.ContentRendered += async (_, _) =>
        {
            var log = new List<string>();
            try { File.Delete(App.ErrorLogPath); } catch { }
            void Check(string what, bool ok) => log.Add((ok ? "PASS  " : "FAIL  ") + what);
            try
            {
                await Task.Delay(1000);
                var folder = (FindChild<Views.PaneView>(a)!.Tab!.Current as ViewModels.FolderLocation)!.Path;
                var b = App.OpenWindow(folder);
                await Task.Delay(1200);
                var paneA = FindChild<Views.PaneView>(a)!;
                var paneB = FindChild<Views.PaneView>(b)!;
                ViewModels.ItemViewModel? Item(Views.PaneView p, string name) => p.Tab!.Items.FirstOrDefault(i => i.Name == name);
                var listA = FindChild<ListView>(paneA)!;

                // 1. Tag notes.txt with Work through the Tags menu in window A.
                listA.SelectedItems.Clear();
                listA.SelectedItems.Add(Item(paneA, "notes.txt"));
                var menu = Views.TagMenu.BuildStandalone(a, listA.SelectedItems.Cast<ViewModels.ItemViewModel>().ToList());
                var work = menu.Items.OfType<MenuItem>().First(m => (string)m.Header == "Tags").Items.OfType<MenuItem>().First(m => (string)m.Header == "Work");
                work.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Task.Delay(300);
                Check("menu tag shows in window A", Item(paneA, "notes.txt")!.Tags.Any(t => t.Name == "Work"));
                Check("menu tag shows in window B immediately", Item(paneB, "notes.txt")!.Tags.Any(t => t.Name == "Work"));
                var sidebarB = (ViewModels.SidebarViewModel)b.DataContext;
                Check("sidebar count updated in window B", sidebarB.TagRows.First(t => t.Name == "Work").Count == 4);

                // 2. Rename it inline in window A; tag must survive, window B must follow.
                listA.SelectedItems.Clear();
                listA.SelectedItem = Item(paneA, "notes.txt");
                paneA.StartRename();
                var it = Item(paneA, "notes.txt")!;
                it.EditName = "meeting-notes.txt";
                typeof(Views.PaneView).GetMethod("CommitRename", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .Invoke(paneA, [it]);
                await Task.Delay(1200);
                Check("rename visible in window B", Item(paneB, "meeting-notes.txt") != null && Item(paneB, "notes.txt") == null);
                Check("tag survived rename", Item(paneB, "meeting-notes.txt")?.Tags.Any(t => t.Name == "Work") == true);

                // 3. New folder in A shows up in B.
                await paneA.NewFolder();
                if (Item(paneA, "New folder") is { IsRenaming: true } nf) nf.IsRenaming = false;
                await Task.Delay(1000);
                Check("new folder visible in window B", Item(paneB, "New folder") != null);

                // 4. Tag view in B lists the renamed file.
                b.ShowTag(App.Tags.FindTag("Work")!.Id);
                await Task.Delay(1200);
                Check("tag view lists renamed file", paneB.Tab!.Items.Any(i => i.Name == "meeting-notes.txt"));
                Check("tag view lists tagged folder", paneB.Tab!.Items.Any(i => i.Name == "Website" && i.IsDirectory));

                // 4a. A value nothing has yet: the empty message names it.
                var unused = App.Tags.CreateTag("Tags: Unused");
                b.ShowTag(unused.Id);
                await Task.Delay(800);
                var emptyMessage = ((TextBlock)paneB.FindName("EmptyText")).Text;
                Check($"an empty value's message names it ({emptyMessage.Split('\n')[0]})", emptyMessage.StartsWith("Nothing is tagged with Tags: Unused yet."));
                App.Tags.DeleteTag(unused.Id);
                b.ShowTag(App.Tags.FindTag("Work")!.Id);
                await Task.Delay(800);

                // 4b. Renamed outside Orbit (like in Obsidian), the tag view follows without being told.
                var renamedFrom = paneB.Tab!.Items.First(i => i.Name == "meeting-notes.txt").FullPath;
                var renamedTo = Path.Combine(Path.GetDirectoryName(renamedFrom)!, "minutes.txt");
                File.Move(renamedFrom, renamedTo);
                await Task.Delay(1500);
                Check("tag view follows a rename made outside Orbit", paneB.Tab!.Items.Any(i => i.Name == "minutes.txt") && !paneB.Tab!.Items.Any(i => i.Name == "meeting-notes.txt"));
                File.Move(renamedTo, renamedFrom);
                await Task.Delay(1000);

                // 5. A change from outside the app (like orbitx) appears in both windows.
                using (var other = new Core.TagStore())
                {
                    var urgent = other.FindTag("Urgent")!;
                    other.AddTag([Path.Combine(folder, "roadmap.xlsx")], urgent.Id);
                }
                await Task.Delay(2500);
                Check("external tag change shows in window A", Item(paneA, "roadmap.xlsx")?.Tags.Any(t => t.Name == "Urgent") == true);
                Check("external tag change shows in B's tag view sidebar", sidebarB.TagRows.First(t => t.Name == "Urgent").Count == 3);

                // 6. Search (Everything) in the current folder.
                paneA.Tab!.SearchText = "budget";
                await Task.Delay(1500);
                Check("folder search finds budget-2027.xlsx", paneA.Tab.Items.Count == 1 && paneA.Tab.Items[0].Name == "budget-2027.xlsx");
                Check("search results carry tags", paneA.Tab.Items.FirstOrDefault()?.Tags.Count == 2);

                // 7. Tags combined with search.
                paneA.Tab.SearchText = "tag:Urgent";
                await Task.Delay(1500);
                var names = string.Join(",", paneA.Tab.Items.Select(i => i.Name).OrderBy(n => n));
                Check($"folder search tag:Urgent → {names}", names == "budget-2027.xlsx,roadmap.xlsx");
                paneA.Tab.SearchText = "tag:Work -tag:Urgent";
                await Task.Delay(1500);
                names = string.Join(",", paneA.Tab.Items.Select(i => i.Name).OrderBy(n => n));
                Check($"folder search tag:Work -tag:Urgent → {names}", names == "meeting-notes.txt,Website");
                paneA.Tab.SearchText = "budget tag:Work";
                await Task.Delay(1500);
                Check("Everything text + tag", paneA.Tab.Items.Count == 1 && paneA.Tab.Items[0].Name == "budget-2027.xlsx");
                paneA.Tab.SearchText = "tag:Nope";
                await Task.Delay(1500);
                Check("unknown tag says so", paneA.Tab.Items.Count == 0 && paneA.Tab.StatusText.Contains("no value called"));
                b.ShowTag(App.Tags.FindTag("Work")!.Id);
                await Task.Delay(1200);
                paneB.Tab!.SearchText = "ext:xlsx";
                Check("tag view filter ext:xlsx", paneB.Tab.Items.Count == 2 && paneB.Tab.Items.All(i => i.Name.EndsWith(".xlsx")));
                paneB.Tab.SearchText = "type:folder";
                Check("tag view filter type:folder", paneB.Tab.Items.Count == 1 && paneB.Tab.Items[0].Name == "Website");
                paneB.Tab.SearchText = "";
                paneA.Tab.SearchText = "";
                await Task.Delay(1500);

                // 8. Undo / redo.
                var notes = Path.Combine(folder, "meeting-notes.txt");
                listA.SelectedItems.Clear();
                listA.SelectedItem = Item(paneA, "meeting-notes.txt");
                paneA.StartRename();
                Item(paneA, "meeting-notes.txt")!.EditName = "minutes.txt";
                typeof(Views.PaneView).GetMethod("CommitRename", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .Invoke(paneA, [Item(paneA, "meeting-notes.txt")]);
                await Undo.UndoAsync(a);
                Check("undo rename", File.Exists(notes) && !File.Exists(Path.Combine(folder, "minutes.txt")));
                await Undo.RedoAsync(a);
                Check("redo rename", !File.Exists(notes) && File.Exists(Path.Combine(folder, "minutes.txt")));
                await Undo.UndoAsync(a);

                var personal = App.Tags.FindTag("Personal")!.Id;
                Undo.ChangeTag([notes], personal, add: true);
                Check("tag applied", App.Tags.GetTagIds(notes).Contains(personal));
                await Undo.UndoAsync(a);
                Check("undo tag", !App.Tags.GetTagIds(notes).Contains(personal));
                await Undo.RedoAsync(a);
                Check("redo tag", App.Tags.GetTagIds(notes).Contains(personal));
                await Undo.UndoAsync(a);

                await paneA.NewFolder();
                var nfItem = Item(paneA, "New folder (2)") ?? Item(paneA, "New folder");
                if (nfItem is { IsRenaming: true }) nfItem.IsRenaming = false;
                var nfPath = nfItem!.FullPath;
                await Undo.UndoAsync(a);
                Check("undo new folder", !Directory.Exists(nfPath));

                var website = Path.Combine(folder, "Website");
                await Undo.CopyOrMoveAsync([notes], website, move: false, a);
                Check("copy made", File.Exists(Path.Combine(website, "meeting-notes.txt")));
                await Undo.UndoAsync(a);
                Check("undo copy", !File.Exists(Path.Combine(website, "meeting-notes.txt")) && File.Exists(notes));

                await Undo.CopyOrMoveAsync([notes], website, move: true, a);
                Check("move made", File.Exists(Path.Combine(website, "meeting-notes.txt")) && !File.Exists(notes));
                Check("tag followed the move", App.Tags.GetTagIds(Path.Combine(website, "meeting-notes.txt")).Length > 0);
                await Undo.UndoAsync(a);
                Check("undo move", File.Exists(notes) && !File.Exists(Path.Combine(website, "meeting-notes.txt")));

                await Undo.RecycleAsync([notes], a);
                Check("recycled", !File.Exists(notes));
                var workId = App.Tags.FindTag("Work")!.Id;
                Check("recycled items don't show when filtering by tag",
                      !App.Tags.Query([workId], Core.TagMatch.Any).Any(r => r.LastKnownPath.EndsWith("meeting-notes.txt", StringComparison.OrdinalIgnoreCase)));
                await Undo.UndoAsync(a);
                Check("undo delete restores from Recycle Bin", File.Exists(notes));
                Check("tag survived delete + restore", App.Tags.GetTagIds(notes).Contains(workId));
                Check("restored item shows when filtering by tag again",
                      App.Tags.Query([workId], Core.TagMatch.Any).Any(r => r.LastKnownPath.Equals(notes, StringComparison.OrdinalIgnoreCase)));

                // 8b. Deleted outside Orbit: counts follow. Gone for good: forgotten on the second check, not the first.
                var gonePath = Path.Combine(folder, "deleted-elsewhere.txt");
                File.WriteAllText(gonePath, "x");
                App.Tags.AddTag([gonePath], workId);
                var countWith = App.Tags.GetTag(workId)!.Count;
                File.Delete(gonePath);
                await Tidy.RunAsync();
                var firstCheck = App.Tags.GetTag(workId)!.Count;
                await Tidy.RunAsync();
                Check($"a file deleted outside Orbit stops counting ({countWith} → {firstCheck} → {App.Tags.GetTag(workId)!.Count})",
                      firstCheck == countWith && App.Tags.GetTag(workId)!.Count == countWith - 1);

                // 8c. Recycled outside Orbit, then found by a view: the sidebar recounts.
                var recycledPath = Path.Combine(folder, "recycled-elsewhere.txt");
                File.WriteAllText(recycledPath, "recycled-elsewhere-marker");
                App.Tags.AddTag([recycledPath], workId);
                AppEvents.RaiseTagsChanged();
                await Task.Delay(300);
                var recycleSidebar = (ViewModels.SidebarViewModel)a.DataContext;
                var rowBefore = recycleSidebar.TagRows.First(t => t.Name == "Work").Count;
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(recycledPath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                await Task.Run(() => App.Tags.Query([workId], Core.TagMatch.Any));
                await Task.Delay(500);
                Check($"a file recycled elsewhere stops counting in the sidebar ({rowBefore} → {recycleSidebar.TagRows.First(t => t.Name == "Work").Count})",
                      recycleSidebar.TagRows.First(t => t.Name == "Work").Count == rowBefore - 1);
                try
                {
                    foreach (var f in Directory.EnumerateFiles(Path.Combine(Path.GetPathRoot(folder)!, "$Recycle.Bin", System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value), "$R*.txt"))
                        if (File.ReadAllText(f) == "recycled-elsewhere-marker") File.Delete(f);
                }
                catch { }

                // 9. Tabs: move to the other pane, split, tear off into a new window.
                var vmA = paneA.Vm!;
                vmA.AddTab(new ViewModels.HomeLocation());
                var moving = vmA.SelectedTab!;
                a.MoveTabToOtherPane(paneA, moving);
                await Task.Delay(500);
                var panes = FindAll<Views.PaneView>(a).ToList();
                Check("split: two panes", a.IsDualPane && panes.Count == 2);
                var right = panes.First(p => p != paneA);
                Check("tab moved into the new pane", right.Vm!.Tabs.Contains(moving) && !vmA.Tabs.Contains(moving));
                right.Vm.AddTab(new ViewModels.HomeLocation());
                a.MoveTabHere(moving, right, paneA, 0);
                await Task.Delay(300);
                Check("tab moved back, first position", vmA.Tabs.IndexOf(moving) == 0 && !right.Vm.Tabs.Contains(moving));
                var before = Application.Current.Windows.OfType<MainWindow>().Count();
                MainWindow.TearOffTab(paneA, moving);
                await Task.Delay(800);
                var torn = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w => w != a && w != b);
                Check("tear-off made a new window with the tab", Application.Current.Windows.OfType<MainWindow>().Count() == before + 1 &&
                      torn != null && FindChild<Views.PaneView>(torn)!.Vm!.Tabs.Contains(moving));
                torn?.Close();
                a.CloseAllTabs(right);
                await Task.Delay(300);
                Check("close all tabs in a pane closes the pane", !a.IsDualPane);

                // 10. Preview pane: on by default, follows the selection; folders show their photos or their contents.
                Check("preview pane is on by default", a.IsPreviewVisible);
                if (!a.IsPreviewVisible) a.TogglePreview();
                listA = FindAll<ListView>(paneA).First(l => l.IsVisible);
                listA.SelectedItems.Clear();
                listA.SelectedItem = Item(paneA, "meeting-notes.txt");
                await Task.Delay(1200);
                var preview = a.Preview;
                var nameText = (TextBlock)preview.FindName("NameText");
                Check("preview shows the selected file", nameText.Text == "meeting-notes.txt");
                // Saved elsewhere (an editor), the preview reloads by itself.
                var previewCode = (ICSharpCode.AvalonEdit.TextEditor)preview.FindName("Code");
                var notesPath = Item(paneA, "meeting-notes.txt")!.FullPath;
                var notesBefore = File.ReadAllText(notesPath);
                File.WriteAllText(notesPath, "changed in an editor");
                await Task.Delay(1500);
                Check($"preview reloads when the file changes ({previewCode.Document.Text.Length} chars)", previewCode.Document.Text == "changed in an editor");
                File.WriteAllText(notesPath, notesBefore);
                await Task.Delay(1000);

                var photosDir = Path.Combine(folder, "Holiday photos");
                Directory.CreateDirectory(photosDir);
                foreach (var (name, color) in new[] { ("beach.png", Colors.SkyBlue), ("sunset.png", Colors.Coral), ("forest.png", Colors.SeaGreen) })
                {
                    var px = new byte[64 * 64 * 4];
                    for (var i = 0; i < px.Length; i += 4) { px[i] = color.B; px[i + 1] = color.G; px[i + 2] = color.R; px[i + 3] = 255; }
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(
                        System.Windows.Media.Imaging.BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, px, 64 * 4)));
                    using var fs = File.Create(Path.Combine(photosDir, name));
                    enc.Save(fs);
                }
                File.WriteAllText(Path.Combine(photosDir, "captions.txt"), "x");
                await Task.Delay(1500); // the folder watcher adds it
                listA.SelectedItems.Clear();
                listA.SelectedItem = Item(paneA, "Holiday photos");
                await Task.Delay(2000);
                var photoGrid = (System.Windows.Controls.Primitives.UniformGrid)preview.FindName("PhotoGrid");
                var loaded = photoGrid.Children.OfType<Border>().Count(b => b.Child is Image { Source: not null });
                Check($"folder preview shows its photos ({photoGrid.Children.Count} tiles, {loaded} loaded)", photoGrid.Children.Count == 3 && loaded == 3);
                var docsDir = Path.Combine(folder, "Plain docs");
                Directory.CreateDirectory(docsDir);
                File.WriteAllText(Path.Combine(docsDir, "a.txt"), "a");
                File.WriteAllText(Path.Combine(docsDir, "b.md"), "b");
                for (var tries = 0; tries < 8 && nameText.Text != "Plain docs"; tries++) // the folder may still be refreshing after the photos were added
                {
                    listA = FindAll<ListView>(paneA).First(l => l.IsVisible);
                    listA.SelectedItems.Clear();
                    listA.SelectedItem = Item(paneA, "Plain docs");
                    await Task.Delay(800);
                }
                await Task.Delay(700);
                var folderList = (StackPanel)preview.FindName("FolderList");
                Check($"folder without photos lists its contents ({folderList.Children.Count} rows)", photoGrid.Children.Count == 0 && folderList.Children.Count == 2);
                if (Environment.GetEnvironmentVariable("ORBIT_SELFTEST_PHOTOSHOT") is { Length: > 0 } photoShot)
                {
                    listA.SelectedItems.Clear();
                    listA.SelectedItem = Item(paneA, "Holiday photos");
                    await Task.Delay(2000);
                    Save((FrameworkElement)a.Content, photoShot);
                }
                listA.SelectedItems.Clear();
                Directory.Delete(photosDir, true);
                Directory.Delete(docsDir, true);
                await Task.Delay(1000);

                // 10b. Two-tone icons use the Windows accent color.
                var duo = FindAll<Views.DuoIcon>(paneA).First();
                var accent = (SolidColorBrush)a.FindResource("AccentTextFillColorPrimaryBrush");
                Check($"icons use the Windows accent ({(duo.Accent as SolidColorBrush)?.Color} = {accent.Color})",
                      (duo.Accent as SolidColorBrush)?.Color == accent.Color && accent.Color != (Color)ColorConverter.ConvertFromString("#9B6BE0"));

                // 10c. Dragging shows the row under the mouse.
                var tagRow = (FrameworkElement)a.TagList.ItemContainerGenerator.ContainerFromIndex(0);
                var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer((UIElement)a.Content);
                using (var ghost = Views.DragGhost.Start(tagRow, a.TagList))
                    Check("dragging a tag shows a ghost of its row", ghost != null && layer?.GetAdorners((UIElement)a.Content)?.OfType<Views.DragGhost>().Any() == true);
                listA = FindAll<ListView>(paneA).First(l => l.IsVisible);
                var fileRow = (FrameworkElement)listA.ItemContainerGenerator.ContainerFromItem(Item(paneA, "meeting-notes.txt"));
                using (var fileGhost = Views.DragGhost.Start(fileRow, listA, 3))
                {
                    var card = fileGhost?.Card;
                    Check($"a long file row's ghost is kept short ({fileRow.ActualWidth:0} → {card?.Width:0})", card != null && card.Width <= 360 && fileRow.ActualWidth > 360);
                    if (card is Grid g && g.Children.OfType<Image>().FirstOrDefault()?.Source is BitmapSource gb && Environment.GetEnvironmentVariable("ORBIT_SELFTEST_GHOSTSHOT") is { Length: > 0 } ghostShot) { var ge = new PngBitmapEncoder(); ge.Frames.Add(BitmapFrame.Create(gb)); using var gs = File.Create(ghostShot); ge.Save(gs); }
                }
                Check("the ghost goes away after the drag", layer?.GetAdorners((UIElement)a.Content)?.OfType<Views.DragGhost>().Any() != true);
                Views.InsertionLine.Show(tagRow, below: true);
                Check("reordering shows where the tag will land", System.Windows.Documents.AdornerLayer.GetAdornerLayer(tagRow)?.GetAdorners(tagRow)?.OfType<Views.InsertionLine>().Any() == true);
                Views.InsertionLine.Hide();

                // 11. Properties for several items opens Windows' dialog.
                Shell.ShowProperties([notes, Path.Combine(folder, "roadmap.xlsx")]);
                await Task.Delay(2000);
                var dialogs = NativeWindows.OwnTopLevel().Where(h => NativeWindows.Title(h).Contains("roadmap", StringComparison.OrdinalIgnoreCase)
                                                                   || NativeWindows.Title(h).Contains("meeting", StringComparison.OrdinalIgnoreCase)
                                                                   || NativeWindows.ClassName(h) == "#32770").ToList();
                Check("multi-item Properties dialog opened (" + string.Join(" | ", dialogs.Select(NativeWindows.Title)) + ")", dialogs.Count > 0);
                foreach (var h in dialogs) NativeWindows.Close(h);
                await Task.Delay(500);

                // 12. Clicking the second pane (here: its tab strip, which doesn't take focus) sends the keyboard there,
                //     so Ctrl+V pastes into that pane's folder.
                a.ToggleDualPane();
                await Task.Delay(800);
                var second = FindAll<Views.PaneView>(a).First(p => p != paneA);
                second.Tab!.Navigate(new ViewModels.FolderLocation(website));
                a.Activate();
                paneA.FocusList();
                await Task.Delay(400);
                var focusBefore = paneA.IsKeyboardFocusWithin;
                var strip = (ListBox)second.FindName("TabStrip");
                strip.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseDownEvent });
                await Task.Delay(400);
                Check($"click on 2nd pane moves the keyboard there (before: pane 1 = {focusBefore})", second.IsKeyboardFocusWithin && !paneA.IsKeyboardFocusWithin);
                a.ToggleDualPane();
                await Task.Delay(500);
                paneA.Tab!.Navigate(new ViewModels.FolderLocation(folder));
                await Task.Delay(800);

                // 12b. "Open in new tab" from the right-click menu, then clicking that tab switches to it.
                Check("folders have icons", paneA.Tab!.Items.Where(i => i.IsDirectory).All(i => i.Icon != null));
                var tabsBefore = paneA.Vm!.Tabs.Count;
                listA.SelectedItems.Clear();
                listA.SelectedItems.Add(Item(paneA, "Website"));
                var itemMenu = (ContextMenu)typeof(Views.PaneView).GetMethod("BuildItemMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .Invoke(paneA, [listA.SelectedItems.Cast<ViewModels.ItemViewModel>().ToList(), new Point(0, 0)])!;
                itemMenu.Items.OfType<MenuItem>().First(m => (string)m.Header == "Open in new tab").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Task.Delay(600);
                var newTab = paneA.Vm.Tabs.FirstOrDefault(t => t.Current is ViewModels.FolderLocation { Path: var np } && np.EndsWith("Website"));
                var tabStrip = (ListBox)paneA.FindName("TabStrip");
                var tabItem = (ListBoxItem)tabStrip.ItemContainerGenerator.ContainerFromItem(newTab!);
                tabItem.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseDownEvent, Source = tabItem });
                await Task.Delay(400);
                Check($"new tab opened ({tabsBefore} → {paneA.Vm.Tabs.Count}) and clicking it switches to it", paneA.Vm.Tabs.Count == tabsBefore + 1 && paneA.Vm.SelectedTab == newTab);
                a.CloseTab(paneA, newTab!);
                await Task.Delay(300);

                // 12c. Tags follow copies: into another folder, a duplicate in the same folder, and tagged items inside a copied folder.
                string[] TagNames(string p) => App.Tags.GetTagIds(p).Select(id => App.Tags.GetTag(id)!.Name).OrderBy(n => n).ToArray();
                var budget = Path.Combine(folder, "budget-2027.xlsx");
                var budgetTags = string.Join(",", TagNames(budget));
                await Undo.CopyOrMoveAsync([budget], website, move: false, a);
                Check($"copy keeps tags ({budgetTags} → {string.Join(",", TagNames(Path.Combine(website, "budget-2027.xlsx")))})",
                      budgetTags.Length > 0 && string.Join(",", TagNames(Path.Combine(website, "budget-2027.xlsx"))) == budgetTags);
                await Undo.UndoAsync(a);
                await Undo.CopyOrMoveAsync([budget], folder, move: false, a); // Windows names it "budget-2027 - Copy.xlsx"
                var dup = Directory.EnumerateFiles(folder, "budget-2027*.xlsx").FirstOrDefault(p => !p.Equals(budget, StringComparison.OrdinalIgnoreCase));
                Check($"duplicate in the same folder keeps tags ({Path.GetFileName(dup)})", dup != null && string.Join(",", TagNames(dup)) == budgetTags);
                await Undo.UndoAsync(a);
                var brief = Path.Combine(website, "brief.docx");
                Undo.ChangeTag([brief], personal, add: true);
                var mobile = Path.Combine(folder, "Mobile app");
                await Undo.CopyOrMoveAsync([website], mobile, move: false, a);
                Check("copied folder keeps its tags and its contents' tags",
                      TagNames(Path.Combine(mobile, "Website")).SequenceEqual(TagNames(website)) && TagNames(Path.Combine(mobile, "Website", "brief.docx")).Contains("Personal"));
                await Undo.UndoAsync(a);

                // 12d. Tags show in the sidebar's order, in every list.
                var sidebarA = (ViewModels.SidebarViewModel)a.DataContext;
                var budgetItem = Item(paneA, "budget-2027.xlsx")!;
                var byName = string.Join(",", budgetItem.Tags.Select(t => t.Name));
                sidebarA.MoveTag(App.Tags.FindTag("Work")!.Id, App.Tags.FindTag("Urgent")!.Id); // Work above Urgent
                await Task.Delay(800);
                var reordered = string.Join(",", Item(paneA, "budget-2027.xlsx")!.Tags.Select(t => t.Name));
                Check($"item tags follow the sidebar order ({byName} → {reordered})", byName == "Urgent,Work" && reordered == "Work,Urgent");
                sidebarA.MoveTag(App.Tags.FindTag("Urgent")!.Id, App.Tags.FindTag("Work")!.Id);
                await Task.Delay(500);

                // 12e. New file: any extension (typed while renaming), or a preset type; undo removes it while empty.
                await paneA.NewFile();
                var nfile = Item(paneA, "New file");
                Check("new file starts renaming as \"New file\"", nfile is { IsRenaming: true });
                if (nfile != null)
                {
                    nfile.EditName = "scratch.md";
                    typeof(Views.PaneView).GetMethod("CommitRename", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .Invoke(paneA, [nfile]);
                }
                Check("new file named with any extension", File.Exists(Path.Combine(folder, "scratch.md")));
                await Undo.UndoAsync(a);
                Check("undo new file (renamed) removes it", !File.Exists(Path.Combine(folder, "scratch.md")));
                await paneA.NewFile(".json");
                if (Item(paneA, "New file.json") is { IsRenaming: true } nj) nj.IsRenaming = false;
                Check("new file with a preset extension", File.Exists(Path.Combine(folder, "New file.json")));
                await Undo.UndoAsync(a);
                Check("undo new file removes it", !File.Exists(Path.Combine(folder, "New file.json")));

                // 13. Archives: zip and 7z made, browsed as folders, extracted.
                var scratch = Path.Combine(Path.GetTempPath(), "Orbit.selftest." + Environment.ProcessId);
                Directory.CreateDirectory(scratch);
                try
                {
                    var src = Path.Combine(scratch, "Website");
                    CopyDir(website, src);
                    // Tags (one with a non-ASCII name) that should travel inside the archives.
                    var aerlig = App.Tags.CreateTag("Ærlig", "teal");
                    App.Tags.AddTag([src], personal);
                    App.Tags.AddTag([Path.Combine(src, "brief.docx")], aerlig.Id);
                    var zip = Services.Archives.Compress([src], "zip");
                    var sevenZ = Services.Archives.Compress([src], "7z");
                    Check("zip and 7z created", File.Exists(zip) && File.Exists(sevenZ));
                    paneA.Tab!.Navigate(new ViewModels.ArchiveLocation(zip, ""));
                    await Task.Delay(800);
                    Check("zip opens as a folder (root shows Website)", paneA.Tab.Items.Any(i => i.Name == "Website" && i.IsDirectory));
                    paneA.Open(paneA.Tab.Items.First(i => i.Name == "Website"));
                    await Task.Delay(800);
                    Check("folder inside the zip lists brief.docx", paneA.Tab.Items.Any(i => i.Name == "brief.docx"));
                    paneA.Tab.GoUp(); await Task.Delay(500);
                    Check("Up inside a zip goes to its root", paneA.Tab.Current is ViewModels.ArchiveLocation { Inner: "" });
                    var listed7z = Services.Archives.List(sevenZ).Select(e => e.Path).ToList();
                    Check("7z lists its files", listed7z.Contains(@"Website\brief.docx"));
                    var outDir = Path.Combine(scratch, "out");
                    Services.Archives.Extract(sevenZ, null, outDir);
                    Check("7z extracts with the same size", new FileInfo(Path.Combine(outDir, "Website", "brief.docx")).Length == new FileInfo(Path.Combine(src, "brief.docx")).Length);
                    var smart = Services.Archives.ExtractSmart(zip); // one top folder, but "Website" already exists → new folder
                    Check("smart extract avoids clobbering (" + string.Join(",", smart.Select(Path.GetFileName)) + ")", smart.Count == 1 && Path.GetFileName(smart[0]).StartsWith("Website ("));
                    var temp = Services.Archives.ExtractToTemp(zip, [@"Website\brief.docx"], "Website");
                    Check("single file extracted for opening/preview", temp.Count == 1 && File.Exists(temp[0]));

                    // Tags inside the archives come back when extracting (not for throwaway temp copies).
                    Check("zip and 7z don't list Orbit's tag file", !Services.Archives.List(zip).Concat(Services.Archives.List(sevenZ))
                        .Any(e => e.Name.Equals(Services.TagCarry.ManifestName, StringComparison.OrdinalIgnoreCase)));
                    var fromZip = Path.Combine(smart.FirstOrDefault() ?? "", "Website"); // "Website" existed, so it went into "Website (2)"
                    Check($"zip extract restores tags ({string.Join(",", TagNames(fromZip))} / {string.Join(",", TagNames(Path.Combine(fromZip, "brief.docx")))})",
                          TagNames(fromZip).Contains("Personal") && TagNames(Path.Combine(fromZip, "brief.docx")).Contains("Ærlig"));
                    Check("7z extract restores tags", TagNames(Path.Combine(outDir, "Website")).Contains("Personal")
                                                      && TagNames(Path.Combine(outDir, "Website", "brief.docx")).Contains("Ærlig"));
                    Check("7z extract leaves no tag file behind", !File.Exists(Path.Combine(outDir, Services.TagCarry.ManifestName)));
                    Check("temp copies for opening stay untagged", App.Tags.GetTagIds(temp[0]).Length == 0);
                    var partOut = Path.Combine(scratch, "part");
                    Services.Archives.Extract(zip, [@"Website\brief.docx"], partOut, "Website");
                    Check("extracting one file from inside a folder keeps its tag", TagNames(Path.Combine(partOut, "brief.docx")).Contains("Ærlig"));
                    App.Tags.DeleteTag(aerlig.Id);
                }
                finally { try { Directory.Delete(scratch, true); } catch { } }
                paneA.Tab!.Navigate(new ViewModels.FolderLocation(folder));
                await Task.Delay(800);

                // 14. Group by.
                paneA.Tab.SetGroupBy(ViewModels.GroupBy.Type);
                await Task.Delay(300);
                var groups = System.Windows.Data.CollectionViewSource.GetDefaultView(paneA.Tab.Items).Groups?.Count ?? 0;
                Check($"group by type makes groups ({groups})", groups >= 2 && Item(paneA, "Website")!.GroupName == "File folder");
                paneA.Tab.SetGroupBy(ViewModels.GroupBy.None);
                await Task.Delay(300);
                Check("ungrouped again", (System.Windows.Data.CollectionViewSource.GetDefaultView(paneA.Tab.Items).Groups?.Count ?? 0) == 0);

                // 15. The view is remembered per folder.
                paneA.SetView(128);
                paneA.Tab.Navigate(new ViewModels.FolderLocation(website));
                await Task.Delay(600);
                var otherSize = paneA.Tab.IconSize;
                paneA.Tab.GoBack();
                await Task.Delay(600);
                Check($"view remembered per folder (other folder {otherSize}, back here {paneA.Tab.IconSize})", otherSize == 0 && paneA.Tab.IconSize == 128);
                paneA.SetView(0);
                await Task.Delay(300);

                // 16. Box selection: drag from empty space below the rows up over them.
                var list = FindChild<ListView>(paneA)!;
                list.SelectedItems.Clear();
                var box = new Views.Marquee(list, new Point(150, list.ActualHeight - 8), toggle: false);
                box.Update(new Point(120, 30));
                box.End();
                Check($"box selection selects the rows it covers ({list.SelectedItems.Count} of {list.Items.Count})", list.SelectedItems.Count == list.Items.Count && list.Items.Count > 2);
                list.SelectedItems.Clear();

                // 17. Folder sizes.
                await paneA.CalculateFolderSizes();
                await Task.Delay(300);
                Check($"folder size calculated (Website = {Item(paneA, "Website")!.SizeText})", Item(paneA, "Website")!.Size > 5000);

                // 18. Command palette.
                a.ShowCommandPalette();
                await Task.Delay(400);
                var hits = a.OpenPalette!.Match("group type");
                Check("palette finds \"Group by: Type\" (" + (hits.FirstOrDefault()?.Name ?? "nothing") + ")", hits.FirstOrDefault()?.Name == "Group by: Type");
                Check("palette lists values", a.OpenPalette.Match("show tags work").Any(c => c.Name == "Show: Tags: Work"));
                a.OpenPalette.Close();
                await Task.Delay(200);

                // 18b. Clicking "Tags" in the sidebar opens the tag filter (the header is inside the section's toggle button).
                var tagsHeader = (TextBlock)a.FindName("TagsHeader");
                var tagsExpander = (Expander)a.FindName("TagsExpander");
                tagsHeader.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                await Task.Delay(300);
                var tagBox = (TextBox)a.FindName("TagSearchBox");
                var sideVm = (ViewModels.SidebarViewModel)a.DataContext;
                var tagsAttr = sideVm.AttributeRows.First(r => r.Name == "Tags");
                if (tagsAttr.IsExpanded) sideVm.ToggleAttribute(tagsAttr); // folded: the filter must still show Urgent
                tagBox.Text = "urg";
                await Task.Delay(200);
                var shownTags = ((ListBox)a.FindName("TagList")).Items.Count;
                Check($"clicking Tags opens the tag filter and it filters ({shownTags} shown)",
                      ((Border)a.FindName("TagSearchBorder")).IsVisible && tagsExpander.IsExpanded && shownTags == 2); // Tags, and Urgent under it
                tagBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(tagBox)!, Environment.TickCount, System.Windows.Input.Key.Escape)
                    { RoutedEvent = UIElement.KeyDownEvent });
                Check("Esc closes the tag filter", tagsHeader.IsVisible && tagBox.Text.Length == 0);
                Check("a folded attribute folds again after filtering", !sideVm.TagRows.Any(r => r.Tag.AttributeId == tagsAttr.Id));
                tagsHeader.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                await Task.Delay(300);
                tagBox.Text = "wo";
                tagBox.Text = "";
                System.Windows.Input.Keyboard.Focus(list);
                await Task.Delay(200);
                Check("an emptied filter closes when it loses focus", tagsHeader.IsVisible && !((Border)a.FindName("TagSearchBorder")).IsVisible);
                sideVm.ToggleAttribute(tagsAttr);

                // 18b. Orbits: saved attribute views, with their own view settings; grouping puts items in each of their groups.
                {
                    var side = (ViewModels.SidebarViewModel)a.DataContext;
                    var urgent = App.Tags.FindTag("Urgent")!; var wk = App.Tags.FindTag("Work")!;
                    var orbit = Services.Orbits.Create("Busy", new ViewModels.TagLocation([wk.Id, urgent.Id], Core.TagMatch.Any, []));
                    var entry = side.Orbits.FirstOrDefault(o => o.Id == orbit.Id);
                    Check($"an Orbit shows in its section ({entry?.Name})", entry != null && entry.Name == "Busy");
                    paneA.Tab.Navigate(entry!.Target);
                    await Task.Delay(1000);
                    var orbitList = (ListBox)a.FindName("OrbitList");
                    Check($"an Orbit tab has its name and highlights it ({paneA.Tab.Title})", paneA.Tab.Title == "Busy" && orbitList.SelectedItem is ViewModels.OrbitEntry { Id: var sel } && sel == orbit.Id);
                    Check($"a new Orbit is grouped by its attribute ({paneA.Tab.GroupSignature})",
                        paneA.Tab.GroupBy == ViewModels.GroupBy.Attribute && paneA.Tab.GroupAttributes.SequenceEqual([urgent.AttributeId!.Value]));
                    var groupBar = FindAll<WrapPanel>(a).First(w => w.Name == "GroupBar" && w.IsVisible);
                    var chips = groupBar.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().ToList();
                    var usedAttrs = paneA.Tab.Items.SelectMany(i => i.Tags).Select(t => t.AttributeId).Distinct().Count();
                    Check($"an Orbit's header offers only attributes its items have ({chips.Count} chips, {usedAttrs} used)", chips.Count == usedAttrs && chips[0].IsChecked == true);
                    chips[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(300);
                    Check("clicking the on chip stops grouping", paneA.Tab.GroupBy == ViewModels.GroupBy.None);
                    paneA.Vm!.AddTab(new ViewModels.WelcomeLocation());
                    await Task.Delay(400);
                    Check($"a new tab shows the welcome page ({paneA.Tab.Title})", paneA.Tab.IsWelcomePage && FindAll<Views.WelcomePage>(a).Any(w => w.IsVisible));
                    Check("file operations are off on the welcome page", !((Button)paneA.FindName("CutButton")).IsEnabled && !((Button)paneA.FindName("DeleteButton")).IsEnabled && !((Button)paneA.FindName("TagButton")).IsEnabled);
                    paneA.Tab.Navigate(new ViewModels.StartLocation());
                    await Task.Delay(600);
                    var homeColumns = FindAll<Views.StartPage>(a).First(p => p.IsVisible).TagCards.Items.OfType<Views.StartAttribute>().ToList();
                    Check($"Home shows a column per attribute with its values ({homeColumns.Count})",
                        homeColumns.Count == App.Tags.GetAttributes().Count && homeColumns.Sum(c => c.Values.Count) == App.Tags.GetTags().Count);
                    paneA.Vm!.CloseTab(paneA.Tab);
                    await Task.Delay(300);
                    var md = Views.MarkdownView.Render("# Title\n\nSome **bold** text.\n\n- a\n- b\n\n| x | y |\n|---|---|\n| 1 | 2 |\n", null);
                    Check($"Markdown renders as a document ({md.Blocks.Count} blocks)",
                        md.Blocks.Count == 4 && md.Blocks.OfType<System.Windows.Documents.List>().Any() && md.Blocks.OfType<System.Windows.Documents.Table>().Any());
                    // A code block in a list item whose code isn't indented (as Obsidian allows) stays in the list.
                    var listCode = Views.MarkdownView.Render("1. **One**\n\n    ```\nhttp://localhost:49704\n    ```\n\n2. **Two**\n", null);
                    var listItems = listCode.Blocks.OfType<System.Windows.Documents.List>().FirstOrDefault()?.ListItems;
                    Check($"a code block in a list item stays there ({listCode.Blocks.Count} blocks)", listCode.Blocks.Count == 1 && listItems?.Count == 2
                        && listItems.First().Blocks.OfType<System.Windows.Documents.Paragraph>().Any(b => (string?)b.Tag == "code"));
                    // Text and code can be selected and copied: the viewer takes focus, and code is part of the document's text.
                    var mdPanel = (FlowDocumentScrollViewer)a.Preview.FindName("MarkdownPanel");
                    var allText = new System.Windows.Documents.TextRange(listCode.ContentStart, listCode.ContentEnd).Text;
                    Check("Markdown preview text and code can be selected", mdPanel.IsSelectionEnabled && mdPanel.Focusable && allText.Contains("One") && allText.Contains("http://localhost:49704"));
                    var srcToggle = (System.Windows.Controls.Primitives.ToggleButton)a.Preview.FindName("SourceToggle");
                    Check("the source button's tooltip uses the text font", !srcToggle.FontFamily.Source.Contains("Icons"));
                    var anyCount = paneA.Tab.Items.Count;
                    paneA.Tab.SortByAttribute(urgent.AttributeId!.Value);
                    await Task.Delay(300);
                    var sortKeys = paneA.Tab.Items.Select(i => i.SortKeyOf(urgent.AttributeId)).ToList();
                    var expected = sortKeys.OrderBy(k => k.Length == 0).ThenBy(k => k, StringComparer.CurrentCultureIgnoreCase).ToList();
                    Check($"sorting by an attribute mixes folders and files ({string.Join(" | ", sortKeys)})",
                        paneA.Tab.Items.Any(i => i.IsDirectory) && sortKeys.SequenceEqual(expected));
                    paneA.Tab.SortBy(ViewModels.SortColumn.Name);
                    paneA.Tab.SetGroupBy(ViewModels.GroupBy.Tags);
                    await Task.Delay(500);
                    var view = System.Windows.Data.CollectionViewSource.GetDefaultView(paneA.Tab.Items);
                    var shown = view.Groups.OfType<System.Windows.Data.CollectionViewGroup>().Sum(g => g.ItemCount);
                    var both = paneA.Tab.Items.Count(i => i.Tags.Any(t => t.Id == urgent.Id) && i.Tags.Any(t => t.Id == wk.Id));
                    Check($"grouping by values shows an item in each of its groups ({shown} rows for {anyCount} items, {both} in both)", both > 0 && shown >= anyCount + both);
                    Services.Orbits.Update(orbit.Id, "Busy work", new ViewModels.TagLocation([wk.Id, urgent.Id], Core.TagMatch.All, []));
                    await Task.Delay(800);
                    Check($"editing an Orbit updates its tab ({paneA.Tab.Title}, {paneA.Tab.Items.Count} items)", paneA.Tab.Title == "Busy work" && paneA.Tab.Items.Count == both);
                    paneA.Tab.Navigate(new ViewModels.TagLocation([wk.Id], Core.TagMatch.All, []));
                    await Task.Delay(600);
                    paneA.Tab.Navigate(Services.Orbits.Resolve(orbit.Id)!);
                    await Task.Delay(600);
                    Check("an Orbit remembers its grouping", paneA.Tab.GroupBy == ViewModels.GroupBy.Tags);
                    paneA.Tab.SetGroupBy(ViewModels.GroupBy.None);
                    Services.Orbits.Delete(orbit.Id);
                    await Task.Delay(300);
                    Check("deleting an Orbit removes it", side.Orbits.Count == 0 && paneA.Tab.Title != "Busy work");
                    App.Settings.Pinned.Add($"tags:all:{urgent.Id}:");
                    Services.Orbits.MigratePins();
                    var migrated = Services.Orbits.All.FirstOrDefault();
                    Check($"a pinned attribute view becomes an Orbit ({migrated?.Name})", migrated?.Name == "Tags: Urgent" && !App.Settings.Pinned.Any(p => p.StartsWith("tags:")));
                    if (migrated != null) Services.Orbits.Delete(migrated.Id);
                    // Orbits kept in settings by earlier versions move to the tag database.
                    App.Settings.Orbits.Add(new Core.OrbitDef("legacy1234", "Old Orbit", $"tags:all:{urgent.Id}:"));
                    Services.Orbits.MigratePins();
                    await Task.Delay(300);
                    Check("Orbits from settings move to the tag database", App.Settings.Orbits.Count == 0 && App.Tags.GetOrbits().Any(o => o.Name == "Old Orbit") && side.Orbits.Any(o => o.Name == "Old Orbit"));
                    Services.Orbits.Delete("legacy1234");
                    // One made with orbitx (another connection to the database) shows up in the sidebar.
                    using (var other = new Core.TagStore(App.Tags.DbPath))
                        other.SaveOrbit(new Core.OrbitDef("", "Made by orbitx", Core.OrbitDef.ViewOf([urgent.Id], Core.TagMatch.All)));
                    await Task.Delay(3000);
                    var external = side.Orbits.FirstOrDefault(o => o.Name == "Made by orbitx");
                    Check($"an Orbit made with orbitx shows up in the sidebar ({side.Orbits.Count} Orbits)", external != null);
                    if (Services.Orbits.All.FirstOrDefault(o => o.Name == "Made by orbitx") is { } made) Services.Orbits.Delete(made.Id);
                }

                // 18c. Folder rules: what arrives in a folder gets values; filters narrow it; folders show a Rules count.
                {
                    var rulesDir = Path.Combine(Path.GetTempPath(), "Orbit.rules." + Environment.ProcessId);
                    var inbox = Path.Combine(rulesDir, "Inbox");
                    Directory.CreateDirectory(Path.Combine(inbox, "sub"));
                    var wkTag = App.Tags.FindTag("Work")!; var urgTag = App.Tags.FindTag("Urgent")!;
                    try
                    {
                        var everything = Services.Rules.Add(new Core.RuleDef("", inbox, false, [wkTag.Id]));
                        var mdOnly = Services.Rules.Add(new Core.RuleDef("", inbox, true, [urgTag.Id], ["md"]));
                        Check("a rule matches by folder, subfolders and extension",
                            Services.Rules.Matches(mdOnly, Path.Combine(inbox, "sub", "a.md"), false) && !Services.Rules.Matches(mdOnly, Path.Combine(inbox, "a.txt"), false)
                            && !Services.Rules.Matches(everything, Path.Combine(inbox, "sub", "a.txt"), false) && Services.Rules.Matches(everything, Path.Combine(inbox, "a.txt"), false)
                            && Services.Rules.Wildcard("invoice-*.pdf", "Invoice-12.PDF") && !Services.Rules.Matches(everything, Path.Combine(inbox, "x.pdf.crdownload"), false));
                        File.WriteAllText(Path.Combine(inbox, "notes.md"), "x");
                        File.WriteAllText(Path.Combine(inbox, "plan.txt"), "x");
                        File.WriteAllText(Path.Combine(inbox, "sub", "deep.md"), "x");
                        await Task.Delay(2800);
                        long[] Ids(params string[] p) => App.Tags.GetTagIds(Path.Combine([inbox, .. p]));
                        var rNotes = Ids("notes.md"); var rPlan = Ids("plan.txt"); var rDeep = Ids("sub", "deep.md");
                        Check($"rules give values to what arrives (notes {rNotes.Length}, plan {rPlan.Length}, deep {rDeep.Length})",
                            rNotes.Contains(wkTag.Id) && rNotes.Contains(urgTag.Id) && rPlan.SequenceEqual([wkTag.Id]) && rDeep.SequenceEqual([urgTag.Id]));
                        App.Tags.RemoveTag([Path.Combine(inbox, "plan.txt")], wkTag.Id);
                        File.WriteAllText(Path.Combine(inbox, "later.txt"), "x");
                        await Task.Delay(2800);
                        Check("a value removed by hand stays removed", Ids("plan.txt").Length == 0 && Ids("later.txt").Contains(wkTag.Id));
                        Check($"a rule finds what's already there ({Services.Rules.Existing(mdOnly).Count})", Services.Rules.Existing(mdOnly).Count == 2);
                        paneA.Tab.Navigate(new ViewModels.FolderLocation(rulesDir));
                        await Task.Delay(1500);
                        var inboxRow = paneA.Tab.Items.FirstOrDefault(i => i.Name == "Inbox");
                        var shownList = FindAll<ListView>(a).First(l => l.IsVisible);
                        shownList.SelectedItems.Clear();
                        await Task.Delay(100);
                        var offWithout = !((Button)paneA.FindName("CopyButton")).IsEnabled;
                        if (inboxRow != null) shownList.SelectedItems.Add(inboxRow);
                        await Task.Delay(100);
                        Check("file operations follow the selection (off without one, on with one)", offWithout && ((Button)paneA.FindName("CopyButton")).IsEnabled && ((Button)paneA.FindName("RenameButton")).IsEnabled);
                        shownList.SelectedItems.Clear();
                        // A rule made by orbitx (another connection to the database) is picked up and shown.
                        using (var other = new Core.TagStore(App.Tags.DbPath))
                            other.SaveRule(new Core.RuleDef("", inbox, false, [urgTag.Id], NamePattern: "*report*"));
                        await Task.Delay(3000);
                        var external = Services.Rules.All.FirstOrDefault(r => r.NamePattern == "*report*");
                        Check($"a rule made with orbitx shows up in Orbit ({Services.Rules.All.Count} rules)", external != null && inboxRow?.RuleCount == "3");
                        if (external != null) Services.Rules.Delete(external.Id);
                        var rulesColumn = (GridViewColumn)paneA.FindName("RulesColumn");
                        Check($"a folder with rules shows how many in the Rules column ({inboxRow?.RuleCount}, width {rulesColumn.Width})", inboxRow?.RuleCount == "2" && rulesColumn.Width > 0);
                        Services.Rules.Delete(everything.Id);
                        Services.Rules.Delete(mdOnly.Id);
                        await Task.Delay(200);
                        Check("deleting the rules hides the Rules column", rulesColumn.Width == 0 && inboxRow?.RuleCount == "");
                    }
                    finally { try { Directory.Delete(rulesDir, true); } catch { } }
                }

                // 19. Home page.
                paneA.Tab.Navigate(new ViewModels.StartLocation());
                await Task.Delay(1500);
                var start = (Views.StartPage)paneA.FindName("StartPage");
                var pinned = (ItemsControl)start.FindName("Pinned");
                var tagCards = (ItemsControl)start.FindName("TagCards");
                Check($"Home page shows (quick access {pinned.Items.Count}, attribute columns {tagCards.Items.Count})", start.IsVisible && pinned.Items.Count > 0 && tagCards.Items.Count == App.Tags.GetAttributes().Count && tagCards.Items.Count > 0 && !list.IsVisible);
                paneA.Tab.SearchText = "budget-2027";
                await Task.Delay(1500);
                Check("searching from Home shows results", !start.IsVisible && paneA.Tab.Items.Any(i => i.Name == "budget-2027.xlsx"));
                paneA.Tab.SearchText = "";

                // 20. Cloud state and transparent thumbnails.
                Check("cloud state: none outside OneDrive", Item(paneA, "budget-2027.xlsx") is null or { Cloud: Services.CloudState.None });
                if (Services.Cloud.Roots.Count > 0)
                    Check("cloud state: OneDrive file without cloud flags = on this device", Services.Cloud.StateOf(Services.Cloud.Roots[0].Path + @"\x.txt", FileAttributes.Normal) == Services.CloudState.Local);
                var png = Path.Combine(Path.GetTempPath(), $"te-alpha-{Environment.ProcessId}.png");
                try
                {
                    var wb = new WriteableBitmap(64, 64, 96, 96, PixelFormats.Bgra32, null); // fully transparent
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(wb));
                    using (var fs = File.Create(png)) enc.Save(fs);
                    var thumb = await Services.Thumbnails.GetAsync(png, 64);
                    var px = new byte[4];
                    thumb?.CopyPixels(new Int32Rect(10, 10, 1, 1), px, 4, 0);
                    Check($"transparent PNG thumbnail stays transparent ({thumb?.Format}, alpha {px[3]})", thumb != null && px[3] == 0 && thumb.Format.BitsPerPixel == 32);
                }
                finally { File.Delete(png); }

                // 21. Black and custom tag colors, sidebar icons, cut-off names, sideways scrolling.
                Check("black is a tag color", Core.TagPalette.Parse("black") == "#1C1C1F");
                var picker = new Views.ColorPicker();
                var roundTrip = new[] { "#1C1C1F", "#E5484D", "#12A594", "#FFFFFF", "#7F3FBF" }.All(h => { picker.SetColor(h); return picker.Hex == h; });
                Check("custom color picker keeps the color it's given", roundTrip);
                var custom = App.Tags.CreateTag("Custom colored", "#123456");
                Check("tags can have any color", App.Tags.GetTags().First(t => t.Id == custom.Id).Color == "#123456");
                App.Tags.DeleteTag(custom.Id);
                var nav = (ItemsControl)a.FindName("QuickList");
                var navEntries = nav.ItemsSource.OfType<ViewModels.NavEntry>().ToList();
                Check($"sidebar has Windows' icons ({navEntries.Count(n => n.HasImage)}/{navEntries.Count})", navEntries.Where(n => n.Name is "Home" or "This PC").All(n => n.HasImage) && navEntries.Count(n => n.HasImage) >= navEntries.Count - 1);
                var longName = "A very long file name that will never fit in the name column, so it has to end with an ellipsis.txt";
                File.WriteAllText(Path.Combine(folder, longName), "x");
                paneA.Tab.Navigate(new ViewModels.FolderLocation(folder));
                await Task.Delay(1500);
                paneA.SetView(0);
                await Task.Delay(500);
                var nameBlock = FindAll<TextBlock>((ListView)paneA.FindName("DetailsList")).FirstOrDefault(t => t.Text == longName);
                Check($"long names are cut off with … ({nameBlock?.ActualWidth:0} px)", nameBlock != null && Views.TrimmedToolTip.IsTrimmed(nameBlock));
                var details = (ListView)paneA.FindName("DetailsList");
                var gv = (GridView)details.View;
                var oldW = gv.Columns[0].Width;
                gv.Columns[0].Width = 3000;
                await Task.Delay(300);
                var sv = FindChild<ScrollViewer>(details)!;
                sv.ScrollToHorizontalOffset(0);
                sv.UpdateLayout();
                Services.HorizontalWheel.Scroll(nameBlock, 120);
                sv.UpdateLayout();
                Check($"tilt wheel scrolls sideways (offset {sv.HorizontalOffset:0})", sv.HorizontalOffset > 0);
                gv.Columns[0].Width = oldW;
                File.Delete(Path.Combine(folder, longName));

                // 22. Nothing went wrong along the way (errors are logged instead of shown in test runs).
                await Task.Delay(300);
                var logged = File.Exists(App.ErrorLogPath) ? File.ReadAllText(App.ErrorLogPath) : "";
                Check("no unexpected errors" + (logged.Length > 0 ? ": " + logged.Split('\n')[0].Trim() : ""), logged.Length == 0);
                b.Close();
            }
            catch (Exception ex) { log.Add("ERROR " + ex); }
            File.WriteAllLines(report, log);
            Application.Current.Shutdown();
        };
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    private static void Save(FrameworkElement content, string file)
    {
        var dpi = VisualTreeHelper.GetDpi(content);
        var w = content.ActualWidth;
        var h = content.ActualHeight;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = content.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White;
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, w, h));
        }
        var bmp = new RenderTargetBitmap((int)(w * dpi.DpiScaleX), (int)(h * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) yield return t;
            foreach (var x in FindAll<T>(c)) yield return x;
        }
    }

    private static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } r) return r;
        }
        return null;
    }
}

internal static class NativeWindows
{
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);

    public static List<IntPtr> OwnTopLevel()
    {
        var me = (uint)Environment.ProcessId;
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { GetWindowThreadProcessId(h, out var pid); if (pid == me && IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    public static string Title(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetWindowText(h, sb, 256); return sb.ToString(); }
    public static string ClassName(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetClassName(h, sb, 256); return sb.ToString(); }
    public static void Close(IntPtr h) => PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
}

