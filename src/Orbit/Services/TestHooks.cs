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
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_GROUPATTR") is { Length: > 0 } groupAttr && App.Tags.FindAttribute(groupAttr) is { } ga)
            {
                FindChild<Views.PaneView>(win)!.Tab?.SetGroupBy(ViewModels.GroupBy.Attribute, ga.Id);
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
                var d = Views.TagDialog.ForScreenshot(win, dialogFor);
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
            if (Environment.GetEnvironmentVariable("ORBIT_SHOT_TOOLTIP") == "1")
            {
                // Open a toolbar button's tooltip the way WPF does (as the button's ToolTip value) and render it.
                var btn = FindAll<Button>(win).First(b => b.ToolTip as string == "Cut (Ctrl+X)");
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

                // 5. A change from outside the app (like tagx) appears in both windows.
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
                sideVm.ToggleAttribute(tagsAttr);

                // 18b. Pinning an attribute selection to Quick access.
                {
                    var side = (ViewModels.SidebarViewModel)a.DataContext;
                    var red = App.Tags.FindTag("Urgent")!; var wk = App.Tags.FindTag("Work")!;
                    var view = new ViewModels.TagLocation([wk.Id, red.Id], Core.TagMatch.All, []);
                    a.TogglePin(view);
                    var entry = side.QuickAccess.FirstOrDefault(n => n.Target is ViewModels.TagLocation);
                    Check($"pinned selection shows in Quick access ({entry?.Name})", entry != null && entry.HasTagIcon && entry.Name.Contains("Urgent") && entry.Name.Contains("Work"));
                    paneA.Tab.Navigate(new ViewModels.TagLocation([red.Id, wk.Id], Core.TagMatch.All, []));
                    await Task.Delay(800);
                    Check("its tab highlights the pin", ((ListBox)a.FindName("QuickList")).SelectedItem == entry);
                    a.TogglePin(view);
                    Check("unpinning removes it", !side.QuickAccess.Any(n => n.Target is ViewModels.TagLocation));
                }

                // 19. Home page.
                paneA.Tab.Navigate(new ViewModels.StartLocation());
                await Task.Delay(1500);
                var start = (Views.StartPage)paneA.FindName("StartPage");
                var pinned = (ItemsControl)start.FindName("Pinned");
                var tagCards = (ItemsControl)start.FindName("TagCards");
                Check($"Home page shows (quick access {pinned.Items.Count}, tags {tagCards.Items.Count})", start.IsVisible && pinned.Items.Count > 0 && tagCards.Items.Count >= 5 && !list.IsVisible);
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

