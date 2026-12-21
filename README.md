# Orbit

A Windows file explorer built around tags (attributes and their values). WPF on .NET 10, Everything for search, SQLite for tags. It takes its accent color
from Windows (Settings → Personalization → Colors) and follows changes while running.

Orbit used to be called TagExplorer; legacy user data is migrated automatically on first run. Tags and settings live in
`%LOCALAPPDATA%\Orbit` (copied from `%LOCALAPPDATA%\TagExplorer` on first run, which is kept as a backup).

The app icon's source is `assets/icon-source.png`; `tools/make-icon.ps1` rebuilds `src/Orbit/app.ico` from it.

**Attribute icons** are SVG files in `src/Orbit/TagIcons` (24×24 viewBox, filled `<path>` elements, `fill-rule="evenodd"` for
holes). `07-folder.svg` is the icon `folder`; the number sets its place in the icon picker and the `<title>` is its tooltip.
Add a file there and rebuild, or drop one in `%LOCALAPPDATA%\Orbit\TagIcons` to use it without rebuilding.

## Install

```powershell
.\install.ps1
```

Installs to `%LOCALAPPDATA%\Programs\Orbit` (and removes an old TagExplorer install), puts `tagx` on your PATH, adds a Start menu shortcut and installs the
`tagx` skill for Claude Code. Needs the .NET 10 desktop runtime and [Everything](https://www.voidtools.com) running (for search).

## Attributes

Everything you tag with is a **value** of an **attribute**: **Squad** has the values Red, Blue and Green, **Feature** has
Returns and Checkout. A file can have several values of the same attribute. A new install starts with the attribute
**Tags** for loose tags (Urgent, Work); you can delete it, and it comes back the next time you add a value without an attribute.

- **Set them:** right-click files/folders → **Attributes** → pick values in each attribute's submenu (the menu stays open,
  so you can pick several), or **New value…**. Works on any number of selected items. Also: the **Attributes** button,
  **Ctrl+G**, or drop files on a value in the sidebar.
- **Create:** **New attribute** in the sidebar; values with **New value…** in an attribute's right-click menu or the
  Attributes menu. A value named `Squad: Red` (in the dialog, the menu or tagx) goes in Squad, which is created if needed;
  a name without an attribute goes in Tags.
- **Browse:** click a value in the sidebar to see everything with it, wherever it is; click an attribute for everything with
  any of its values. **Ctrl+click** to combine; **Alt+click** hides items with a value. The chevron folds an attribute's values away.
- **Filtering:** with several selected, **Match All** shows items that have every one of them (Red and Black: only items
  that are both), **Match Any** items with at least one. A selected attribute counts as any of its values: Squad and
  Urgent with Match All = items with some Squad value that are also Urgent.
- **Look:** the attribute decides the icon, the value decides the color: Squad's values all have Squad's icon, and Red, Blue
  and Green each have their own color. Chips show just the value (Red), with Squad: Red as the tooltip.
- **Manage:** right-click a value to rename, recolor, move it to another attribute (or drop it on one) or delete it;
  right-click an attribute to rename it, change its icon, add a value or delete it.
- **Columns:** the details view has a column per attribute that something in the list has a value of (click its header
  to sort by it). **View → All attributes in one column** puts them in one Attributes column.
- **Group by → Squad** (View menu) groups a list by Squad's values; a file with two gets a group like "Blue, Red".
- **Order:** attributes and values appear in the order you drag them into in the sidebar, everywhere (file list, preview,
  Home, menus). While dragging, a line shows where it will land.
- Values are stored per file id, so they follow files and folders through renames and moves on the same drive, and survive
  apps that save by replacing the file. Copies made in Orbit (paste, drag, duplicates, moves to another drive) get the same
  values, including tagged items inside copied folders.
- **Archives keep them:** *Compress to ZIP / 7z* stores the values in the archive (a zip's comment; a small hidden
  `.orbit-tags.json` entry in a 7z), and extracting with Orbit puts them back. Ones missing on this computer are created.
- **Upgrading:** an older tag database is upgraded once when opened. Plain tags become values of Tags (keeping their files
  and colors; they take Tags' icon), with copies kept as `tags.db.before-attributes` and `tags.db.before-tags`. Old tags
  named like "Client: Acme" end up as Tags values; right-click one → **Turn "Key: Value" values into attributes…** (also in
  the command palette and `tagx convert`) makes Acme a value of Client, after showing the list and backing up the database.

## Search with attributes

The search box (and the address bar, for the whole PC) takes plain words plus:

| Term | Means |
|---|---|
| `tag:Work` or `#Work` | has the value (any attribute, Tags first; `tag:"Squad: Red"` for one attribute's) |
| `-tag:Urgent` or `!#Urgent` | doesn't have the value |
| `squad:red`, `squad:red;blue`, `squad:*` | has that value of the attribute Squad (either of several; any value). `-squad:red` excludes it |
| `ext:pdf;docx` | extension |
| `type:folder`, `type:file` | folders or files only |
| `size:>10mb`, `size:1mb-5mb` | size |
| `dm:today`, `dm:thisweek`, `dm:lastmonth`, `dm:2026-12`, `dm:>2026-12-01` | date modified |
| `content:invoice`, `content:"due date"` | the file's text contains it (also `text:`). Everything reads the files, so it's slower: use it in a folder or with other terms |

`tag:Work ext:pdf dm:thisyear` in a folder finds this year's Work PDFs anywhere below it. Inside a tag view the same terms filter
what's shown.

## Explorer features

Tabs (Ctrl+T/W, Ctrl+Shift+T, middle-click; right-click a tab to duplicate, close others/to the right/all, move to the other
pane or a new window; drag tabs to reorder, onto the other pane, onto a pane's left/right edge to split, or out of the window to
tear them off), preview pane (on by default, Alt+P hides it; follows the selection: images, video and audio, PDFs, code and text with
highlighting, a folder's photos as a grid or else its contents, Windows' thumbnails for the rest), undo/redo (Ctrl+Z/Ctrl+Y: rename, move, copy, delete to Recycle Bin, new folder, tagging), details or icon views
with thumbnails (View button, Ctrl+mouse wheel, Ctrl+Shift+1/2/3/6), multiple windows (Ctrl+N), two panes (Ctrl+\\, F6), breadcrumbs and typed
paths (Ctrl+L; text that isn't a path searches the PC), instant search in the current folder (Ctrl+F), back/forward/up
(incl. mouse buttons), cut/copy/paste interoperable with Windows Explorer, drag and drop (the dragged rows travel with the mouse), inline rename (F2),
recycle/permanent delete, a Recycle Bin view (in Quick access: original location, date deleted and tags; restore with
Ctrl+R, delete permanently, empty; restored items keep their tags), new folder, new file of any type (right-click → *New file*, Ctrl+Alt+N: type the name and
extension), quick-access pins, hidden files (Ctrl+H), sorting, properties (also for several items at
once), Windows' own context
menu (**Show more options** or Shift+right-click), Open in Terminal. All windows update together, including changes made
by `tagx`. Session (tabs, panes, size) is restored on start.

More:

- **Home page** (new tabs open here): quick access and cloud folders, your tags, recent files, drives. Type in its search box
  to search the whole PC.
- **Command palette** (Ctrl+Shift+P): type to find any command, view, tag ("add tag work") or folder.
- **Archives**: open zip, 7z, rar, tar(.gz/.xz/.bz2/.zst), iso and cab like folders (zip on double-click, others via
  right-click → *Open as folder*), open or drag files out of them, *Extract here* (Ctrl+Shift+E; one top-level item goes
  straight in, several get their own folder), *Extract to "name\"*, *Compress to → ZIP / 7z*. Uses Windows' built-in tar.exe;
  extracting and compressing can be undone.
- **Box selection**: drag from empty space; Ctrl+drag adds to the selection.
- **Group by** name, type, date modified, size, tags or location (View or Sort menu), and a second sort key (Shift+click a
  column header, or Sort → *Then by*).
- **Each folder remembers its view**, sort and grouping (also tag views and archives). View → *Use this view for all folders*
  sets the default and forgets the per-folder ones.
- **OneDrive status** on files and folders (online-only, on this device, always on this device), and a *Cloud* section in the
  sidebar for OneDrive and other synced folders.
- **Folder sizes** on demand (View menu, right-click on empty space, or the palette). Everything answers instantly if its
  *Index folder sizes* option is on; otherwise folders are added up in the background.

**Make it your default explorer:** `…` menu → *Open folders in Orbit by default* (folders, drives and Win+E; your
user account only; reversible from the same menu).

**Runs in the background:** like Windows Explorer, Orbit keeps running after you close its last window, so the next
window opens instantly. Click the Orbit tray icon to open a window; right-click it (or use the `…` menu) for *Start
Orbit when I sign in* and *Quit Orbit*. `install.ps1` closes the running Orbit itself and starts the new one.

## For agents: `tagx`

```
tagx tags                                   list every value ("Tags: Work", "Squad: Red")
tagx tag <paths...> --tag Work [--color blue]  Work goes in the attribute Tags
tagx untag <paths...> --tag Work
tagx find --tag Work --tag Urgent [--attr Squad] [--any] [--not Done] [--under C:\Projects] [--files|--dirs] [--json]
tagx show <paths...>
tagx search "ext:pdf invoice" | tagx tag - --tag Invoices
tagx tag <paths...> --tag "Squad: Red"      a value of the attribute Squad (created if needed)
tagx attrs                                  list attributes and their values
tagx attr create|rename|icon|delete <name> ...
tagx move <tag> <attribute>                 move a value to another attribute
tagx convert [--dry-run]                    turn "Key: Value" tags into attribute values
```

Run `tagx --help` for everything. `TAGX_DB` points it (and the app) at another database, for testing.

## Layout

- `src/Orbit.Core` — tag store (SQLite + NTFS file ids), Everything IPC client, folder listing with file ids
- `src/Orbit` — the WPF app (builds `Orbit.exe`)
- `src/tagx` — command-line tool
- `skills/tagx` — Claude Code skill

Dev builds go to `%TEMP%\Orbit.build` (the source path is too long for MSBuild's default `obj` folders).
`ORBIT_SELFTEST=<report.txt>` runs a scripted two-window UI test; `ORBIT_SCREENSHOT=<file.png>` renders the window and exits.
