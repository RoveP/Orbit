---
name: orbitx
description: Tag files and folders, and find them by tag, in the user's Orbit tag database (Orbit was called TagExplorer before, and orbitx was called tagx). Use when the user asks to tag, untag or label files or folders, asks which files have a tag ("find my Work files", "what's tagged Urgent"), wants to list, create, rename, recolor or delete tags, or refers to organizing files by tags. Also use it to make Orbits (saved views like "Red checkout" in the sidebar) and to set up automatic folder rules ("tag everything I save in Invoices as Bills", "every .md in Notes gets Tags: Notes"). Also use its Everything search to locate files before tagging them.
---

# orbitx: the user's file tags

The user organizes files and folders with tags in Orbit, their file explorer. `orbitx` reads and writes the same
database, so anything you do shows up in the app within a couple of seconds.

Tags follow files through renames and moves on the same drive, so a path from `orbitx find` is always the current one.

Every tag is a **value of an attribute** (Orbit calls them attributes): `Team: Red` is the value Red of the attribute
Team, and a name without an attribute (`Work`) is a value of the attribute **Tags**. `orbitx tags` lists full names like
"Tags: Work" and "Team: Red"; `orbitx attrs` lists attributes with their values. A bare name finds a value when only one
attribute has it (Tags first).

## Commands

```
orbitx tags [--json]                                  list tags, colors and item counts
orbitx find --tag A [--tag B] [--attr S] [--any] [--not C] [--under <folder>] [--files|--dirs] [--json]
orbitx show <path>... [--json]                        tags on given files/folders
orbitx tag <path>... --tag A [--tag B] [--color <c>]  add tags (missing tags are created)
orbitx untag <path>... --tag A                        remove tags
orbitx create <name> [--color <c>]
orbitx rename <name> <new-name>
orbitx color <name> <color>
orbitx delete <name>                                  removes the tag from every item
orbitx search <everything query> [--limit N] [--json] search the whole PC with Everything
orbitx prune                                          forget items whose files were deleted
orbitx colors                                         color names
orbitx attrs [--json]                                 attributes, their icons and values
orbitx attr create|rename|icon|delete <name> ...
orbitx move <tag> <attribute>                         move a value to another attribute
orbitx rules [--json]                                 folder rules: what arrives in a folder gets values
orbitx rule add <folder> --tag A [--tag B] [--sub] [--ext md,txt] [--name <pattern>] [--files|--dirs] [--apply]
orbitx rule remove|on|off <id>                        ids from `orbitx rules` (the start of one is enough)
orbitx orbits [--json]                                Orbits (saved views in Orbit's sidebar) and their item counts
orbitx orbit add <name> [--tag A]... [--attr S]... [--any] [--not C]... [--color <c>]
orbitx orbit rename|color|remove <name> ...           by name, or the start of an id from `orbitx orbits`
```

- `find` with several `--tag` means items with ALL of them; add `--any` for items with ANY of them. `--not` excludes.
  `--attr Team` means "any value of Team" (`--attr Team --tag Urgent` = some Team value and Urgent).
- Tag names are case-insensitive.
- Paths: absolute paths are safest. `*` and `?` work in the last part of a path. `-` reads paths from stdin, one per line,
  which is the way to tag many files: `orbitx search "ext:pdf invoice" --limit 500 | orbitx tag - --tag Invoices`
  (check the search output first; drop the trailing "... more" line, or raise `--limit`).
- Use `--json` when you need to process results; plain output is one path per line, folders end in `\`.
- Rules: Orbit applies them while it runs (it stays in the tray) and catches up when it starts. They only add values,
  never remove them. `--sub` includes subfolders; `--ext` and `--name` (a word in the name, or a pattern with `*`/`?`)
  narrow it; `--apply` also tags what is already there.
- Orbits: `orbit add` takes the same `--tag`/`--attr`/`--any`/`--not` as `find`, and the Orbit appears in Orbit's
  sidebar within seconds, grouped by its first attribute. Check the selection with `orbitx find` first; the Orbit shows
  what that finds, now and later. Removing an Orbit never touches files or tags.
- Everything query syntax works in `search`: `ext:docx`, `path:Projects`, `dm:thisweek`, `size:>10mb`, `folder:`, `file:`.

## How to work

1. Before tagging with a name the user did not spell out exactly, run `orbitx tags` and reuse an existing tag
   (e.g. use "Work" rather than creating "work-stuff"), in the attribute it already lives in. Use `Attribute: Value` when
   the user names a kind of thing ("Team: Red", "Client: Acme"); otherwise a plain name goes in Tags. Create a new tag only when nothing fits; pick a color with
   `--color` if the user named one, otherwise let orbitx choose.
2. When the files to tag come from a search, show the user how many items and a sample of paths before tagging
   more than about 20 items, unless they clearly asked for all of them.
3. Ask before `orbitx delete` and before `untag` on many items: say which tag and how many items it is on. Tags are the
   user's way of organizing files, and a deleted tag cannot be restored. `orbitx` never changes or deletes the files themselves.
4. Before `orbitx rule add`, say the rule in one sentence ("everything placed in Downloads\Invoices gets Tags: Bills") and,
   when the user wants existing files included, how many items `--apply` would tag (count them with `orbitx search` or a
   directory listing first). Ask before removing a rule or an Orbit the user made.
5. After changing tags or rules, report what changed in one line (tag or rule, number of items).

If `orbitx` is not found, Orbit's tools are not installed: tell the user to run `install.ps1` from a clone of https://github.com/RoveP/Orbit.
