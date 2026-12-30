<div align="center">

# SizeLS

### What is filling this drive? Answered in seconds, for you or for your AI.

A disk space analyzer for Windows: a clean window, a real command line, and tools an AI agent can call.
Free, open source, nothing runs in the background, nothing is uploaded.

[Speed](#speed) · [The window](#the-window) · [For AI agents](#for-ai-agents) · [Command line](#command-line) · [Build it](#build-it)

<img src="docs/img/map.png" alt="SizeLS showing C:\Windows as a map: folders as green blocks, as big as the space they take, with their contents inside" width="900">

</div>

## Speed

Ask an AI agent what is filling a drive and it writes a script, or runs `du`. Then you wait. Then you ask a second question, and it walks the whole drive again.

<img src="docs/img/speed.png" alt="Seconds to measure a drive with 845,704 files: SizeLS 0.8, PowerShell 11.3, a Python script 108. find was stopped after 14 minutes, still not finished." width="900">

| What the AI uses | Whole drive, 845,704 files | A `node_modules`, 17,295 files | The next question |
|---|---|---|---|
| **SizeLS** | **0.8 s** | **0.2 s** | **under 0.1 s**, the scan is still in memory |
| PowerShell, `Get-ChildItem -Recurse` | 11.3 s | 1.4 s | the same again |
| Python, `os.walk` | 108 s | 0.7 s | the same again |
| `find` in Git Bash | stopped after 14 minutes | 1.5 s, but 71 s the first time | the same again |
| `du` in Git Bash | not measured | 1.4 s | the same again |

`find`, `du` and the Python script open every single file to ask its size. SizeLS and PowerShell get the sizes together with the folder's list of names.

<sub>Measured on 30 December 2026 on one PC (Ryzen 7 7800X3D, SATA SSD, Windows 11), start-up time included, and every tool that finished found the same files. The drive's file list was already in memory. When it is not, everything waits for the disk: version 1 needed 40 seconds for this drive then, and version 2 took 5 seconds on a half-loaded one. `node_modules` is the median of three rounds. All runs and the scripts are in [docs/benchmark](docs/benchmark). Your numbers will differ.</sub>

Version 2 reads each folder once instead of twice, and no longer waits for one level of folders to finish before it starts the next:

| Drive | Files | Version 1 | Version 2 |
|---|---|---|---|
| Data drive | 845,704 | 1.2 s | **0.5 s** |
| Projects drive | 1,060,531 | 2.5 s | **1.7 s** |
| System drive | 3,508,580 | 35.7 s | **22.6 s** |

## The window

<img src="docs/img/list.png" alt="The list: folders sorted by size, each with a bar for its share. The drive names are blurred on purpose" width="900">

- **Drives on the left**, with how full they are. Click one. A drive that is almost full turns pink.
- **List, Map, Types.** The same folder as a sorted list, as blocks, or by what kind of files it is made of.
- **Folders open in place** with the arrow, or double-click to go in.
- **Find by name** looks through everything you scanned, at any depth, while you type.
- **Mark** something with Space to see how much deleting it would free. Nothing is touched.
- **Delete** goes to the Recycle Bin, and asks first with the names and sizes.
- **Reports** behind the `⋯` button: duplicates, largest and oldest files, empty folders, longest paths. You can also save a scan and compare it with a later one.
- Light and dark, following Windows.

| Key | |
|---|---|
| Enter | open |
| Right / Left | show or hide what is inside |
| Backspace | up one folder |
| Alt+Left / Alt+Right | back, forward (mouse side buttons work too) |
| Ctrl+F / Ctrl+L | find by name / type a path |
| 1, 2, 3 | List, Map, Types |
| F5 / F6 | scan again / only what changed |
| Esc | clear the search, or stop |

## For AI agents

`sizels -mcp` serves the scanner over the [Model Context Protocol](https://modelcontextprotocol.io). For Claude Code:

```powershell
claude mcp add -s user sizels -- C:\path\to\sizels\cmd\sizels.exe -mcp
```

| Tool | Answers |
|---|---|
| `drives` | how full is every drive |
| `sizes` | what is taking up space in this drive or folder |
| `find` | files and folders by name, extension, size or date, at any depth |
| `report` | duplicates, types, largest, oldest, newest, empty, longest |

- **Read-only.** There is no delete tool, so an agent can look but not clean up on its own.
- A scan stays in memory for 5 minutes, so follow-up questions do not touch the disk. Every answer says how old its scan is, and `fresh` scans again.
- Answers are short tables, not file dumps, and they say when folders could not be read or rows were left out.

## Command line

```
sizels F:/                                        what is directly inside F:
sizels C:\Users -sort modified -level 2 -limit 30 what changed lately, two levels down
sizels D:\Games -all -only-files -limit 50        the 50 biggest files, at any depth
sizels E:\ -report duplicates                     files with the same content
sizels D:\ -before 2025-06-01 -level 2            what nobody touched for a while
sizels C:\Users -ext .mp4 -ext .mkv -min-size 1GB big videos
```

It prints the result and nothing else. `sizels -help` lists every option; these are the useful ones:

| | |
|---|---|
| Where | `-level <n>`, `-all`, `-files`, `-only-files`, `-tree`, `-limit <n>` (0 = all) |
| Order | `-sort size\|pct\|name\|path\|modified\|created\|accessed\|files\|folders\|ext`, `-asc`, `-desc` |
| Filter | `-min-size 100MB`, `-ext .mp4`, `-name text`, `-since 2026-01-01`, `-before 2025-06-01` |
| Columns | `-cols size,pct,files,folders,modified,created,accessed,ext,attrs,owner,type,name,path`, `-bytes` `-kb` `-mb` `-gb` |
| Scanning | `-depth <n>`, `-fold 10KB`, `-no-files`, `-no-hidden`, `-no-system`, `-owner`, `-follow-junctions`, `-admin` |
| Reports | `-report largest\|largest-files\|oldest\|newest\|oldest-folders\|newest-folders\|longest\|empty\|empty-files\|types\|duplicates` |
| Output | `-json`, `-export a.csv;b.xml;c.json`, `-shot chart.png`, `-quiet`, `-progress` |

## Good to know

- **Sizes are binary**: 1 GB is 1024³ bytes, the same as Explorer. They are the length of the files, not the space they occupy, so compressed files, sparse files and hard links make the total differ from what Windows calls "used".
- **Links to other folders are not followed**, so nothing is counted twice.
- **Some folders need administrator rights.** They are counted as "could not be read", never skipped silently. The shield at the top restarts the window as administrator on the same folder, and `-admin` does it for a command. Windows then does not let you drop folders onto the window.
- **Last opened dates can be days old**, because Windows writes them late.
- A whole system drive takes memory: about 1.3 GB at its peak for 3.5 million files.

## Build it

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download) or newer.

```powershell
.\build.ps1 -Install -Test
```

That builds `cmd\` (small, needs the .NET 10 desktop runtime), puts it on your PATH and runs the self-test. It also builds `dist\sizels.exe`, one file that needs nothing installed.

No third-party packages. MIT license.
