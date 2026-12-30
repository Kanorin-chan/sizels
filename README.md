<div align="center">

# SizeLS

### What is filling this drive? Answered in seconds, for you or for your AI.

A disk space analyzer for Windows: a clean window, a real command line, and tools an AI agent can call.
Free, open source, nothing runs in the background, nothing is uploaded.

[**Download**](https://github.com/Kanorin-chan/sizels/releases/latest) · [Speed](#speed) · [The window](#the-window) · [For AI agents](#for-ai-agents) · [Command line](#command-line) · [Quick answers](#quick-answers) · [Build it](#build-it)

<img src="docs/img/map.png" alt="SizeLS showing C:\Windows as a map: folders as green blocks, as big as the space they take, with their contents inside" width="900">

</div>

## Speed

<img src="docs/img/speed.png" alt="Seconds to measure a system drive with 3.5 million files: SizeLS 24, WizTree 28, WizTree as administrator 13, PowerShell 311. A Python script was stopped after 10 minutes, not finished." width="900">

**WizTree reads the index. We don't. We open every folder ourselves.**

[WizTree](https://diskanalyzer.com/) is the famous fast one, so I tested against it. As administrator it reads the drive's own list of files (the *Master File Table*), and on my system drive that makes it twice as fast as SizeLS. Without administrator rights, SizeLS was faster on every drive I tried.

| Drive | Files | SizeLS | WizTree | WizTree as administrator |
|---|---|---|---|---|
| Kingston NV3, NVMe, system drive | 3,514,000 | **24 s** | 28 s | **13 s** |
| Gigabyte 256 GB, SATA SSD | 1,067,000 | **2.0 s** | 3.2 s | 7.0 s |
| WD Green 480 GB, SATA SSD | 845,704 | **0.7 s** | 2.3 s | 9.7 s |
| The same WD Green, right after clearing Windows' memory of it | 845,704 | **8.7 s** | not measured | 14.5 s |

The index is read from the disk every time, about 1 KB per file. That pays off on a huge, fast drive, and costs time on a slower one.

<sub>Middle of three runs on 30 December 2026, start-up included, with the file list already in Windows' memory except in the last row (average of two). WizTree 4.35 can only answer by writing a file, so its time includes a very small one. SizeLS run as administrator took 28 s on the system drive, because it can then read more folders.</sub>

### The drives

So you can judge the numbers above, this is how fast the drives are without any of these programs:

| Drive | Big reads | Small random reads |
|---|---|---|
| Kingston NV3 1 TB (NVMe) | 5,538 MiB/s | 11,422 per second |
| WD Green 480 GB (SATA) | 517 MiB/s on a new file, 68 to 273 on files months old | 3,885 per second on a new file |
| Gigabyte GSTFS30256GTTD 256 GB (SATA) | 510 MiB/s | 6,093 per second |

<sub>Measured with Microsoft [DiskSpd](https://github.com/microsoft/diskspd) 2.3, Windows' cache off: 1 MiB blocks, 8 at a time, and 4 KiB blocks, one at a time. The PC is a Ryzen 7 7800X3D with Windows 11.</sub>

### What an AI agent uses today

Ask an AI agent what is filling a drive and it writes a script, or runs `du`. Then you wait. Then you ask a second question, and it walks the whole drive again.

| What the AI uses | System drive, 3.5 million files | WD Green, 845,704 files | A `node_modules`, 17,295 files | The next question |
|---|---|---|---|---|
| **SizeLS** | **24 s** | **0.8 s** | **0.2 s** | **under 0.1 s**, the scan is still in memory |
| PowerShell, `Get-ChildItem -Recurse` | 311 s | 11.3 s | 1.4 s | the same again |
| Python, `os.walk` | never finished, stopped after 10 minutes | 108 s | 0.7 s | the same again |
| `find` in Git Bash | not measured | never finished, stopped after 14 minutes | 1.5 s, but 71 s the first time | the same again |
| `du` in Git Bash | not measured | not measured | 1.4 s | the same again |

`find`, `du` and the Python script open every single file to ask its size. SizeLS and PowerShell get the sizes together with the folder's list of names.

<sub>The first scan after a restart waits for the disk, whatever you use. All runs and the scripts are in [docs/benchmark](docs/benchmark). Your numbers will differ.</sub>

### Version 2 against version 1

It reads each folder once instead of twice, and no longer waits for one level of folders to finish before it starts the next. These are scan times only, without start-up:

| Files | Version 1 | Version 2 |
|---|---|---|
| 845,704 | 1.2 s | **0.5 s** |
| 1,060,531 | 2.5 s | **1.7 s** |
| 3,508,580 | 35.7 s | **22.6 s** |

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

`sizels -mcp` serves the scanner over the [Model Context Protocol](https://modelcontextprotocol.io). [Download](https://github.com/Kanorin-chan/sizels/releases/latest) the exe, put it somewhere it can stay, then for Claude Code:

```powershell
claude mcp add -s user sizels -- C:\path\to\sizels.exe -mcp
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

With the downloaded exe, add `| Out-Host` in PowerShell, or the result lands after the next prompt. The version you build yourself does not need it.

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

## Quick answers

**What is taking up space on my Windows drive?**
Download `sizels.exe`, open it and click the drive. The biggest folders are at the top. Nothing to install.

**Is it a WizTree or WinDirStat alternative?**
Yes. Pick WizTree if you have one huge, fast drive and don't mind running it as administrator. Pick SizeLS if you want no administrator prompt, a command line that prints its answer, or tools for an AI agent. I haven't timed WinDirStat or TreeSize.

**How can Claude or another AI agent check my disk space?**
Add SizeLS as an MCP server, see [For AI agents](#for-ai-agents). One scan, then every follow-up question is answered from memory.

**Can the AI delete my files with it?**
No. The AI tools can only look. Deleting is only in the window, goes to the Recycle Bin and asks first.

**Why does Windows warn me when I open it?**
The exe isn't signed. If you would rather not trust it, build it yourself with the steps below.

**Does it send anything anywhere?**
No. There is no network code in it.

## Build it

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download) or newer.

```powershell
.\build.ps1 -Install -Test
```

That builds `cmd\` (small, needs the .NET 10 desktop runtime), puts it on your PATH and runs the self-test. It also builds `dist\sizels.exe`, one file that needs nothing installed.

No third-party packages. MIT license.
