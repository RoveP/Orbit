# Orbit

A Windows file explorer built around tags (attributes and their values). WPF on .NET 9, Everything for search, SQLite for tags. It takes its accent color
from Windows (Settings → Personalization → Colors) and follows changes while running.

Orbit used to be called TagExplorer; legacy user data is migrated automatically on first run. Tags and settings live in
`%LOCALAPPDATA%\Orbit` (copied from `%LOCALAPPDATA%\TagExplorer` on first run, which is kept as a backup).

The app icon's source is `assets/icon-source.png`; `tools/make-icon.ps1` rebuilds `src/Orbit/app.ico` from it.

**Attribute icons** are SVG files in `src/Orbit/TagIcons` (24×24 viewBox, filled `<path>` elements, `fill-rule="evenodd"` for
holes). `07-folder.svg` is the icon `folder`; the number sets its place in the icon picker and the `<title>` is its tooltip.
Add a file there and rebuild, or drop one in `%LOCALAPPDATA%\Orbit\TagIcons` to use it without rebuilding.

## Install

Run **`OrbitSetup.exe`** and click Install. That's it: no admin rights, and nothing else to install first (.NET comes
with it). Get it from the [Releases](https://github.com/RoveP/Orbit/releases) page, or build it yourself (below).

The one screen of choices:

- **Install Everything** (ticked, shown only if it's missing): [Everything](https://www.voidtools.com) powers *Search
  this PC*; the installer gets it with winget. Orbit works without it, just without that search.
- **Open folders in Orbit instead of Windows Explorer** (not ticked): folders, drives and Win+E. Switch back from the `…`
  menu any time.
- **Start Orbit when I sign in** (not ticked).
- **Add orbitx to PATH** and **install the orbitx skill for Claude Code** (ticked; the skill only if Claude Code is there).

Orbit goes to `%LOCALAPPDATA%\Programs\Orbit` with a Start menu shortcut, and shows up in *Settings → Apps → Installed
apps*, where you can uninstall it. Running a newer `OrbitSetup.exe` updates it: it closes the running Orbit (saving the
open tabs) and keeps your choices. Your tags and settings in `%LOCALAPPDATA%\Orbit` are never touched, not even by
uninstalling. An old TagExplorer install's data is copied over on first run.

**Building the installer:** `.\build-installer.ps1` makes `dist\OrbitSetup.exe`. It needs the .NET 9 SDK (or newer) and
Inno Setup 6, and offers to install whichever is missing with winget.

**From source, without the installer:** `.\install.ps1` builds and installs into the same folder (so it can update an
installer install and the other way round), puts `orbitx` on your PATH, adds the Start menu shortcut and the Claude Code
skill, and starts Orbit in the background. It offers the .NET 9 SDK and Everything with winget if they're missing
(`-Yes` installs them without asking). Re-run it after changing the code.

## Attributes

Everything you tag with is a **value** of an **attribute**: **Team** has the values Red, Blue and Green, **Feature** has
Returns and Checkout. A file can have several values of the same attribute. A new install starts with the attribute
**Tags** for loose tags (Urgent, Work); you can delete it, and it comes back the next time you add a value without an attribute.

- **Set them:** right-click files/folders → **Attributes** → pick values in each attribute's submenu (the menu stays open,
  so you can pick several), or **New value…**. Works on any number of selected items. Also: the **Attributes** button,
  **Ctrl+G**, or drop files on a value in the sidebar.
- **Create:** right-click the Attributes section → **New attribute…**; values with **New value…** in an attribute's right-click menu or the
  Attributes menu. A value named `Team: Red` (in the dialog, the menu or orbitx) goes in Team, which is created if needed;
  a name without an attribute goes in Tags.
- **Browse:** click a value in the sidebar to see everything with it, wherever it is; click an attribute for everything with
  any of its values. **Ctrl+click** to combine; **Alt+click** hides items with a value. The chevron folds an attribute's values away.
- **Filtering:** with several selected, **Match All** shows items that have every one of them (Red and Black: only items
  that are both), **Match Any** items with at least one. A selected attribute counts as any of its values: Team and
  Urgent with Match All = items with some Team value that are also Urgent.
- **Look:** the attribute decides the icon, the value decides the color: Team's values all have Team's icon, and Red, Blue
  and Green each have their own color. Chips show just the value (Red), with Team: Red as the tooltip.
- **Manage:** right-click a value to rename, recolor, move it to another attribute (or drop it on one) or delete it;
  right-click an attribute to rename it, change its icon, add a value or delete it.
- **Columns:** the details view has a column per attribute that something in the list has a value of (click its header
  to sort by it). **View → All attributes in one column** puts them in one Attributes column.
- **Group by → Team** (View menu) groups a list by Team's values; a file with two values shows in both groups.
  **Also group by → Feature** nests groups: each team, then each feature inside it.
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
  the command palette and `orbitx convert`) makes Acme a value of Client, after showing the list and backing up the database.

## Orbits

An Orbit is a saved view of your attributes, with a name: *Red team* (Team: Red), *UI tests*, *Notes*, *Personal
projects*. They are at the top of the sidebar, then Attributes, then **Locations** (Quick access, Cloud and Drives: the
regular file explorer).

- **Create:** right-click the Orbits section → **New Orbit…** (starts from what you have selected under Attributes); also
  right-click a value or attribute → **Save as Orbit…**, a tab → **Save as Orbit…**, or the command palette. Pick a name,
  a color, which attributes (any of their values) and values it shows, and whether items need all of them or any.
- **Manage:** right-click an Orbit to rename, edit what it shows, change its color, move it up or down (or drag it) or delete it. Deleting
  only removes the saved view. Tabs showing an Orbit follow your changes.
- **Inside an Orbit:** the filter box narrows it further (`team:red`, `ext:pdf`, `dm:thisweek`, words), and each Orbit
  remembers its own view, sort and grouping. An Orbit opens as a dashboard: a header with its name, what it shows, how
  many items, an **Edit** button and **Group by** chips for the attributes its items have. Click a chip to group by it,
  more to nest (Team, then Feature), an on chip to stop. A new Orbit starts grouped by the attribute it's about; each
  group gets a titled line with the value's icon.
- Attribute views pinned to Quick access in earlier versions become Orbits.

### Rules

A rule gives values automatically to what arrives in a folder: *everything placed in Inbox gets Team: Red*, *files
ending .md in Documents or its subfolders get Tags: Notes*, *anything named \*invoice\* in Downloads gets Tags: Bills*.

- **Make one:** right-click a folder (or the empty space in it, or its tab) → **New rule for this folder…**, or
  **Rules…** in the ⋯ menu or the command palette, or ask an AI assistant (it uses `orbitx rule add`). Pick the folder (and whether its subfolders count), optionally only
  files or only folders, extensions (`md, txt`) and a name (a word it contains, or a pattern like `invoice-*.pdf`), and
  the values to give. It can also give them to what's already there.
- **When:** while Orbit runs (it stays in the tray), anything created, saved, downloaded, moved or copied into the
  folder gets the values a moment later; a download gets them when it finishes. When Orbit starts it catches up on
  what arrived while it wasn't running.
- **Only adds:** a value you remove from a file by hand stays removed.
- **See them:** folders with rules show how many in the **Rules** column (it appears when a folder in the list has
  some); click the count to see, switch off, edit or delete them.

## Search with attributes

The search box (and the address bar, for the whole PC) takes plain words plus:

| Term | Means |
|---|---|
| `tag:Work` or `#Work` | has the value (any attribute, Tags first; `tag:"Team: Red"` for one attribute's) |
| `-tag:Urgent` or `!#Urgent` | doesn't have the value |
| `team:red`, `team:red;blue`, `team:*` | has that value of the attribute Team (either of several; any value). `-team:red` excludes it |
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
highlighting, Markdown formatted (the {} button shows its source), a folder's photos as a grid or else its contents, Windows' thumbnails for the rest), undo/redo (Ctrl+Z/Ctrl+Y: rename, move, copy, delete to Recycle Bin, new folder, tagging), details or icon views
with thumbnails (View button, Ctrl+mouse wheel, Ctrl+Shift+1/2/3/6), multiple windows (Ctrl+N), two panes (Ctrl+\\, F6), breadcrumbs and typed
paths (Ctrl+L; text that isn't a path searches the PC), instant search in the current folder (Ctrl+F), back/forward/up
(incl. mouse buttons), cut/copy/paste interoperable with Windows Explorer, drag and drop (the dragged rows travel with the mouse), inline rename (F2),
recycle/permanent delete, a Recycle Bin view (in Quick access: original location, date deleted and tags; restore with
Ctrl+R, delete permanently, empty; restored items keep their tags), new folder, new file of any type (right-click → *New file*, Ctrl+Alt+N: type the name and
extension), quick-access pins, hidden files (Ctrl+H), sorting, properties (also for several items at
once), Windows' own context
menu (**Show more options** or Shift+right-click), Open in Terminal. All windows update together, including changes made
by `orbitx`. Session (tabs, panes, size) is restored on start.

More:

- **Welcome page** (Orbit and new tabs open here): what Orbit is about and how to start, with buttons for a new attribute, a new
  Orbit or Home, and the handy keys. Type in its search box to search the whole PC.
- **Home page**: quick access and cloud folders, a column per attribute with its values as rows, recent files, drives.
  Type in its search box to search the whole PC.
- **Markdown** previews formatted, code blocks colored by their language and scrolling sideways instead of wrapping.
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
Orbit when I sign in* and *Quit Orbit*. Updating (with `OrbitSetup.exe` or `install.ps1`) closes the running Orbit itself.

## For agents: `orbitx`

```
orbitx tags                                   list every value ("Tags: Work", "Team: Red")
orbitx tag <paths...> --tag Work [--color blue]  Work goes in the attribute Tags
orbitx untag <paths...> --tag Work
orbitx find --tag Work --tag Urgent [--attr Team] [--any] [--not Done] [--under C:\Projects] [--files|--dirs] [--json]
orbitx show <paths...>
orbitx search "ext:pdf invoice" | orbitx tag - --tag Invoices
orbitx tag <paths...> --tag "Team: Red"      a value of the attribute Team (created if needed)
orbitx attrs                                  list attributes and their values
orbitx attr create|rename|icon|delete <name> ...
orbitx move <tag> <attribute>                 move a value to another attribute
orbitx rules [--json]                         folder rules
orbitx rule add <folder> --tag "Tags: Bills" [--sub] [--ext pdf] [--name *invoice*] [--files|--dirs] [--apply]
orbitx rule remove|on|off <id>
orbitx orbits [--json]                      Orbits and their item counts
orbitx orbit add "Red checkout" --tag "Team: Red" --tag "Feature: Checkout" [--attr S] [--any] [--not C] [--color teal]
orbitx orbit rename|color|remove <name> ...
orbitx convert [--dry-run]                    turn "Key: Value" tags into attribute values
```

Run `orbitx --help` for everything. `ORBIT_DB` points it (and the app) at another database, for testing.

### Connecting AI apps: `orbitx mcp`

`orbitx mcp` is an MCP server (stdio), so apps that can't run commands themselves can still use Orbit: Claude Desktop,
ChatGPT's desktop app (developer mode), Copilot in VS Code, Cursor and others. Add it to the app's MCP servers; for
Claude Desktop that's `%APPDATA%\Claude\claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "orbit": { "command": "C:\\Users\\<you>\\AppData\\Local\\Programs\\Orbit\\orbitx.exe", "args": ["mcp"] }
  }
}
```

`install.ps1` prints this with your path filled in (after `OrbitSetup.exe`, it's the path above with your user name). Tools: `list_attributes`, `find_items`, `get_item_tags`,
`tag_items`, `untag_items`, `search_pc`, `list_orbits`, `create_orbit`, `remove_orbit`, `list_rules`, `add_rule`,
`remove_rule`. Each runs the matching orbitx command. Removing values, Orbits and rules is marked destructive, so apps
ask first; deleting values and attributes is left to Orbit and the command line.

## Layout

- `src/Orbit.Core` — tag store (SQLite + NTFS file ids), Everything IPC client, folder listing with file ids
- `src/Orbit` — the WPF app (builds `Orbit.exe`)
- `src/orbitx` — command-line tool
- `skills/orbitx` — Claude Code skill (other AI apps connect through `orbitx mcp`)
- `installer/Orbit.iss` — the installer (Inno Setup), built by `build-installer.ps1`; `tools/prerequisites.ps1` finds and offers missing tools

Dev builds go to `%TEMP%\Orbit.build` (the source path is too long for MSBuild's default `obj` folders).
`ORBIT_SELFTEST=<report.txt>` runs a scripted two-window UI test; `ORBIT_SCREENSHOT=<file.png>` renders the window and exits.
