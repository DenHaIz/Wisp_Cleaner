<p align="center"><img src="docs/logo.png" width="96" alt="Wisp Cleaner"></p>

<h1 align="center">Wisp Cleaner</h1>

<p align="center">Frees disk space and removes programs completely on Windows 10 and 11</p>

<p align="center">
<a href="https://github.com/DenHaIz/Wisp_Cleaner/releases/latest/download/WispCleaner.exe"><b>Download</b></a>
&nbsp;·&nbsp; <a href="https://github.com/DenHaIz/Wisp_Cleaner/releases/latest">What's new</a>
&nbsp;·&nbsp; <a href="README.md">Русский</a>
</p>

---

## Disk clean-up

The program finds what you no longer need: temporary files, leftovers of Windows updates, caches of browsers and apps, the Recycle Bin. It first shows how much space they take, and deletes only what is ticked.

- Clean all drives or just one.
- Cleans for every user of the computer at once.
- Documents, photos, passwords and browser history stay where they are.
- Can clean by itself: daily, weekly, or when the disk runs low on space.

![Disk clean-up](docs/en/clean.png)

## Removing programs

Tick one or more programs and press "Remove". Afterwards Wisp Cleaner looks for the folders, shortcuts and records left behind and offers to remove them.

- Removes ordinary programs and Microsoft Store apps.
- If a program will not go or its uninstaller is missing, use the "Force" button.
- Shows programs that were removed only partly.
- Tells you honestly what could not be removed, and why.

![Removing programs](docs/en/programs.png)

## Also inside

- **Browsers** — cache, cookies and history, separately for each profile.
- **Files** — the largest files, identical files and the folders that take the most space. What you delete goes to the Recycle Bin and can be restored.
- **Exclusions** — folders the program never touches.

## How to start

1. [Download WispCleaner.exe](https://github.com/DenHaIz/Wisp_Cleaner/releases/latest/download/WispCleaner.exe). There is nothing to install.
2. Open the file and allow it to run as administrator: without that Windows does not let system junk be deleted.

The file is not signed, so Windows may show a warning. To check that the file is genuine, compare it with the SHA-256 checksum on the release page.

No ads and no data collection. Settings and backups are kept next to the program.

---

<sub>Build it yourself: <code>build.cmd</code>; it needs only .NET Framework 4.8, which is part of Windows. How the program works: <a href="HANDOFF.md">HANDOFF.md</a> (in Russian). <a href="LICENSE">MIT</a> license © DenHaIz. The data in the pictures is invented.</sub>
