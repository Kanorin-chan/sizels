# SizeLS: CLAUDE.md

Disk space analyzer. C# / .NET 10 WinForms, no packages. One exe: window, command line, AI tools (`-mcp`).

## Read before you write

1. `README.md`: what it does and what it promises
2. This file
3. The file you are about to change, whole. The code is right when a doc disagrees; fix the doc.

Search before adding a function. These exist already:

| Need | Use |
|---|---|
| Scan / quick rescan | `Scan/ScanEngine.cs`: `Scan(path)`, `Rescan(root)` (rolls back when cancelled) |
| Node for a path | `FsNode.At(path)` |
| Any walk over the tree | `Reports.Walk` (no recursion, can be cancelled) |
| Search by name, reports | `Reports.Find`, `Reports.Run` |
| Rows with CLI filters and order | `Cli.Pick(root, options)`, `Cli.Table(rows, total, options, writer)`. `Mcp.cs` is only a translation onto these |
| Sizes as text, and back | `Format.Size`, `Format.Change` (signed), `Format.TryBytes` |
| "What would this free" | `WhatIf` (path -> bytes) |
| Administrator: are we, restart, read protected folders | `Util/Admin.cs` |
| Slow work in the window | `MainForm.Work(text, act)`: progress, Stop, errors. Never on the UI thread |

## Rules

- **Look [K]: minimal, "when in doubt leave it out".** No menu bar, toolbar or status bar; rare things go behind `⋯`. All colours are in `UI/Theme.cs`, named by use. One accent, one warning colour.
- **Nothing may shift [K].** The heading has a fixed height and carries messages and progress.
- Controls are hand-drawn (`Painted`): sizes through `S(n)`, fonts from the control's font, never raw pixels.
- **The list never sorts or edits `FsNode.Children`**; it has its own rows. The scanner may be using them.
- History is kept by path, because a rescan replaces nodes.
- `Mcp.cs` stays read-only. No delete or move tool.
- Memory: C: (3.5M files) peaks at 1.27 GB. One full path per node would add hundreds of MB. In loops over everything use `PathLength()` or `Name`, not `FullPath`.

## Check it

- `.\build.ps1 -Test`: 60+ checks, including the real window driven off screen.
- See it: `cmd\sizels.exe -gui out.png F:\ -view map -theme dark` (also `-find text`). It leaves the saved settings alone.
- `cmd\` is on PATH and used by running AI sessions. `build.ps1` moves locked files aside; sessions keep the old version until they restart.
- `sizels.com` is `sizels.exe` with the PE subsystem set to console, so terminals wait for output. Made by `build.ps1`.

## State (2026-12-30, version 2.0.0)

- [x] Engine, CLI, AI tools: self-test, plus real scans of C:, F: and W: with the same totals as version 1.
- [x] Window: self-test and screenshots at 150% scaling. Not tried: moving it between screens with different scaling.
- [ ] Reading the NTFS index directly (MFT). Would help the first scan after a restart, but needs administrator rights.
- Measured speeds: `docs/benchmark/results.txt`. WizTree as administrator (MFT) beats us on C: (13 s against 28 s) and loses on the SATA drives, so an MFT reader only pays off on big, fast drives.
