[README.md](https://github.com/user-attachments/files/36018249/README.md)
# 🛡️ Unlocker Files — File & Folder Lock Finder

**Unlocker Files** is a lightweight, zero-external-dependency Windows desktop utility written in C# (`.NET Framework 4.x` / WinForms) that identifies which processes are locking a file or folder and lets you inspect or terminate them.

Instead of Windows' generic *"The action can't be completed because the file/folder is open in another program"* message, **Unlocker Files** queries the native **Windows Restart Manager API** (`rstrtmgr.dll`) to display the exact Process Name, PID, and Executable Path—both in the WinForms interface and from the Windows Explorer context menu.

---

## 📸 Screenshots

### Main Application Window

![Main Application Window](docs/screenshot1.png)

### Windows Explorer Context Menu Integration

![Explorer Context Menu](docs/screenshot2.png)

---

## ✨ Key Features

- **Dual Execution Modes (GUI + Helper):**
  - **GUI Mode:** Full WinForms interface with file and folder pickers, details `ListView`, top menu bar (`File`, `Help`), status strip, context menus, and an **About** dialog.
  - **Explorer Helper Mode (`/action:<mode> "<path>"`):** Supports headless actions (`info`, `copyexe`, `terminate`) triggered directly from Windows Explorer without opening the main window.
- **Native Windows Restart Manager Engine:**
  - Uses P/Invoke (`RmStartSession`, `RmRegisterResources`, `RmGetList`, `RmEndSession`) to query active locks without third-party drivers.
  - Scans folders in batches of **256 files** to avoid argument/buffer limits on large directories, with a fallback to top-level scanning if recursive enumeration hits an error.
- **Process Details & Safe Termination:**
  - Displays Process Name, PID, Executable Path, Start Time, CPU Time, Working Set (KB), Main Window Title, Responding status, and Session ID.
  - Prompts for confirmation before calling `Process.Kill()` and `WaitForExit(3000)`, reporting per-process results on failure.
- **Self-Contained Build Script:**
  - Compiles directly via `csc.exe` (`BUILD.CMD`) with `unblock.ico`, `app.manifest`, and an embedded Base64 window icon.

---

## 📖 Documentation

For a full walkthrough with interface and context menu screenshots, see [User Guide (HTML)](docs/UserGuide.html).

---

## 🚀 Installation

1. Go to the [Releases](https://github.com/SAMEH-MUSTAFA1/UnlockerFiles/releases) page.
2. Download the latest `UnlockerFiles-Setup.exe` (or grab `src/UnlockerFiles.exe` directly from the repository).
3. Run the installer (Administrator privileges may be required to register Explorer context menus).

---

## 📂 Repository Structure

```text
UnlockerFiles/
├── docs/
│   ├── index.html          # GitHub Pages landing page
│   ├── UserGuide.html      # Detailed HTML user documentation
│   ├── screenshot1.png     # Main WinForms UI screenshot
│   └── screenshot2.png     # Explorer context menu screenshot
├── src/
│   ├── Program.cs          # Complete C# source (Program, LockFinder, MainForm)
│   ├── AssemblyInfo.cs     # Assembly metadata attributes
│   ├── app.manifest        # Windows UAC & visual styles manifest
│   ├── unblock.ico         # Application icon
│   ├── BUILD.CMD           # One-click csc.exe build script
│   └── UnlockerFiles.exe   # Compiled Windows executable
├── LICENSE                 # MIT License (Copyright 2026 SAMEH MUSTAFA)
└── README.md               # Repository & code documentation
```

---

## 🏗️ Architecture & Code Walkthrough

The application lives in `src/Program.cs` under the `WinFormsFileLockFinder` namespace and is structured into three components:

### 1. Entry Point & Command-Line Dispatcher (`Program`)

`Program.Main(string[] args)` routes execution into one of two modes:

- **Helper Mode (`/action:<action> "<path>"`):** When `args` starts with `/action:`, `Main` parses the action (`info`, `copyexe`, `terminate`) and target path and calls `RunHelperAction` without starting the main form:
  - `info` (`ShowLockInfoDialog`): Queries locking processes and shows a summary dialog with PIDs, executable paths, and start times.
  - `copyexe` (`CopyExecutablePath`): Copies locking executable paths to the clipboard (or falls back to the target path when none are found/accessible).
  - `terminate` (`TerminateLockingProcesses`): Lists locking processes, asks for confirmation, calls `Kill()` and `WaitForExit(3000)`, and reports successes and failures.
- **GUI Mode:** Without an `/action:` argument, `Main` enables visual styles and runs `MainForm(args)`. If `args[0]` is an existing file or folder path, it pre-fills the path box automatically.

### 2. Restart Manager P/Invoke Engine (`LockFinder`)

`LockFinder` wraps the native Windows Restart Manager API (`rstrtmgr.dll`):

- **Resource Enumeration:** Collects files via `Directory.GetFiles(path, "*", SearchOption.AllDirectories)` for folders (falling back to `SearchOption.TopDirectoryOnly` on error) or uses `[ path ]` for a single file.
- **Session Lifecycle:** Calls `RmStartSession` with a unique `Guid` session key and always closes the handle in a `finally` block using `RmEndSession`.
- **Batched Registration & Two-Pass Query:** Registers files in batches of `256` with `RmRegisterResources`. Calls `RmGetList` once with a `null` buffer to read `pnProcInfoNeeded` (`ERROR_MORE_DATA` = `234`), allocates `RM_PROCESS_INFO[pnProcInfoNeeded]`, and calls `RmGetList` again to retrieve process entries.
- **Deduplication & Safe Metadata Access:** Tracks seen PIDs in a `HashSet<int>` so multi-file locks from one process appear once. `TryGetMainModulePath` and `SafeGet` catch exceptions from protected or cross-bitness processes and return fallback strings instead of crashing.

### 3. WinForms Interface (`MainForm`)

`MainForm` builds its UI in code and adapts to DPI and window resizing:

- **Layout Panels:** Uses `TableLayoutPanel` and `FlowLayoutPanel` with `AutoScaleMode.Font` so buttons, labels, and the `ListView` stay aligned across window sizes.
- **Icon Loading:** `LoadIconFromBase64` decodes an embedded Base64 icon string into a `MemoryStream` and assigns `this.Icon`.
- **Context Menus & Status Sync:**
  - **Path Box Menu:** Provides Cut, Copy, Paste, Copy Path, and Show Locking Apps Info... with dynamic enable/disable checks on `Opening`.
  - **Process List Menu:** Right-clicking selects the row under the cursor and offers Show Process Info..., Copy Executable Path, and Terminate Process.
  - **Dual Status Updates:** `SetStatus` updates both `_statusLabel` above the list and `_statusBarStatus` in the bottom `StatusStrip`.
- **Assembly Metadata:** `GetAssemblyDescription` and `GetAssemblyCopyright` read attributes from `AssemblyInfo.cs` for the `About` dialog.

---

## 🛠️ Building from Source

### Prerequisites

- Windows with `.NET Framework 4.x` installed (`csc.exe` under `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\` or `Framework\v4.0.30319\`).

### Build Command

Run `BUILD.CMD` inside `src/`:

```batch
csc.exe /nologo /target:winexe /platform:anycpu /optimize+ /warn:4 ^
  /out:UnlockerFiles.exe ^
  /win32icon:unblock.ico ^
  /win32manifest:app.manifest ^
  /reference:System.dll ^
  /reference:System.Core.dll ^
  /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll ^
  Program.cs AssemblyInfo.cs
```

Targeting `anycpu` lets the executable run as a 64-bit process on 64-bit Windows, which helps `Process.MainModule` inspect 64-bit processes without cross-bitness access errors.

---

## 🖱️ Usage

### 1. Graphical Interface

1. Run `UnlockerFiles.exe` (run **As Administrator** if you need to inspect or terminate elevated processes).
2. Click **Select File** or **Select Folder**, or enter a path into the text box.
3. Click **Scan Locks**.
4. Right-click a row for **Show Process Info...**, **Copy Executable Path**, or **Terminate Process**, or select a row and click **Terminate Selected Process**.

### 2. Windows Explorer Context Menu (`.reg`)

If registering manually, update the executable and icon paths to match your installation folder and import a `.reg` file with entries like these:

```reg
Windows Registry Editor Version 5.00

; ==================== FILES ====================

[HKEY_CLASSES_ROOT\*\shell\FileLockFinderInfo]
@="Show Process Info"
"Icon"="C:\\Program Files\\Unlocker Files\\unblock.ico"

[HKEY_CLASSES_ROOT\*\shell\FileLockFinderInfo\command]
@="\"C:\\Program Files\\Unlocker Files\\UnlockerFiles.exe\" \"/action:info\" \"%1\""

[HKEY_CLASSES_ROOT\*\shell\FileLockFinderCopyExe]
@="Copy Executable Path"
"Icon"="C:\\Program Files\\Unlocker Files\\unblock.ico"

[HKEY_CLASSES_ROOT\*\shell\FileLockFinderCopyExe\command]
@="\"C:\\Program Files\\Unlocker Files\\UnlockerFiles.exe\" \"/action:copyexe\" \"%1\""

[HKEY_CLASSES_ROOT\*\shell\FileLockFinderTerminate]
@="Terminate Process"
"Icon"="C:\\Program Files\\Unlocker Files\\unblock.ico"

[HKEY_CLASSES_ROOT\*\shell\FileLockFinderTerminate\command]
@="\"C:\\Program Files\\Unlocker Files\\UnlockerFiles.exe\" \"/action:terminate\" \"%1\""

; ==================== FOLDERS ====================

[HKEY_CLASSES_ROOT\Directory\shell\FileLockFinderInfo]
@="Show Process Info"
"Icon"="C:\\Program Files\\Unlocker Files\\unblock.ico"

[HKEY_CLASSES_ROOT\Directory\shell\FileLockFinderInfo\command]
@="\"C:\\Program Files\\Unlocker Files\\UnlockerFiles.exe\" \"/action:info\" \"%V\""

[HKEY_CLASSES_ROOT\Directory\shell\FileLockFinderCopyExe]
@="Copy Executable Path"
"Icon"="C:\\Program Files\\Unlocker Files\\unblock.ico"

[HKEY_CLASSES_ROOT\Directory\shell\FileLockFinderCopyExe\command]
@="\"C:\\Program Files\\Unlocker Files\\UnlockerFiles.exe\" \"/action:copyexe\" \"%V\""

[HKEY_CLASSES_ROOT\Directory\shell\FileLockFinderTerminate]
@="Terminate Process"
"Icon"="C:\\Program Files\\Unlocker Files\\unblock.ico"

[HKEY_CLASSES_ROOT\Directory\shell\FileLockFinderTerminate\command]
@="\"C:\\Program Files\\Unlocker Files\\UnlockerFiles.exe\" \"/action:terminate\" \"%V\""
```

---

## ⚠️ Limitations & Safety Notes

- **Restart Manager Scope:** Restart Manager tracks open file handles. If a folder is held open solely as a process's Current Working Directory (CWD) without an open file handle inside it, Restart Manager may report no locks.
- **Data Loss Warning:** `Process.Kill()` terminates a process immediately without giving the application a chance to prompt to save unsaved changes.

---

## 👨‍💻 Author & License

- **Developer:** SAMEH MUSTAFA (`samehmustafa111@gmail.com`)
- **License:** [MIT License](LICENSE)
