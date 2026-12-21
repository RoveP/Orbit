---
name: tagx
description: Tag files and folders, and find them by tag, in the user's Orbit tag database (Orbit was called Orbit before). Use when the user asks to tag, untag or label files or folders, asks which files have a tag ("find my Work files", "what's tagged Urgent"), wants to list, create, rename, recolor or delete tags, or refers to organizing files by tags. Also use its Everything search to locate files before tagging them.
---

# tagx: the user's file tags

The user organizes files and folders with tags in Orbit, their file explorer. `tagx` reads and writes the same
database, so anything you do shows up in the app within a couple of seconds.

Tags follow files through renames and moves on the same drive, so a path from `tagx find` is always the current one.

Every tag is a **value of an attribute** (Orbit calls them attributes): `Squad: Red` is the value Red of the attribute
Squad, and a name without an attribute (`Work`) is a value of the attribute **Tags**. `tagx tags` lists full names like
"Tags: Work" and "Squad: Red"; `tagx attrs` lists attributes with their values. A bare name finds a value when only one
attribute has it (Tags first).

## Commands

```
tagx tags [--json]                                  list tags, colors and item counts
tagx find --tag A [--tag B] [--attr S] [--any] [--not C] [--under <folder>] [--files|--dirs] [--json]
tagx show <path>... [--json]                        tags on given files/folders
tagx tag <path>... --tag A [--tag B] [--color <c>]  add tags (missing tags are created)
tagx untag <path>... --tag A                        remove tags
tagx create <name> [--color <c>]
tagx rename <name> <new-name>
tagx color <name> <color>
tagx delete <name>                                  removes the tag from every item
tagx search <everything query> [--limit N] [--json] search the whole PC with Everything
tagx prune                                          forget items whose files were deleted
tagx colors                                         color names
tagx attrs [--json]                                 attributes, their icons and values
tagx attr create|rename|icon|delete <name> ...
tagx move <tag> <attribute>                         move a value to another attribute
```

- `find` with several `--tag` means items with ALL of them; add `--any` for items with ANY of them. `--not` excludes.
  `--attr Squad` means "any value of Squad" (`--attr Squad --tag Urgent` = some Squad value and Urgent).
- Tag names are case-insensitive.
- Paths: absolute paths are safest. `*` and `?` work in the last part of a path. `-` reads paths from stdin, one per line,
  which is the way to tag many files: `tagx search "ext:pdf invoice" --limit 500 | tagx tag - --tag Invoices`
  (check the search output first; drop the trailing "... more" line, or raise `--limit`).
- Use `--json` when you need to process results; plain output is one path per line, folders end in `\`.
- Everything query syntax works in `search`: `ext:docx`, `path:Projects`, `dm:thisweek`, `size:>10mb`, `folder:`, `file:`.

## How to work

1. Before tagging with a name the user did not spell out exactly, run `tagx tags` and reuse an existing tag
   (e.g. use "Work" rather than creating "work-stuff"), in the attribute it already lives in. Use `Attribute: Value` when
   the user names a kind of thing ("Squad: Red", "Client: Acme"); otherwise a plain name goes in Tags. Create a new tag only when nothing fits; pick a color with
   `--color` if the user named one, otherwise let tagx choose.
2. When the files to tag come from a search, show the user how many items and a sample of paths before tagging
   more than about 20 items, unless they clearly asked for all of them.
3. Ask before `tagx delete` and before `untag` on many items: say which tag and how many items it is on. Tags are the
   user's way of organizing files, and a deleted tag cannot be restored. `tagx` never changes or deletes the files themselves.
4. After changing tags, report what changed in one line (tag, number of items).

If `tagx` is not found, Orbit's tools are not installed: tell the user to run `install.ps1` from a clone of https://github.com/RoveP/Orbit.
