# FastEdit

A fast, lightweight text and hex editor for Windows, built with WPF (.NET 8), AvalonEdit, and Fluent Design (WPF UI).

![.NET 8](https://img.shields.io/badge/.NET-8.0-blue)
![WPF](https://img.shields.io/badge/WPF-Fluent%20Design-blue)
![License](https://img.shields.io/badge/license-MIT-green)
[![CI](https://github.com/gumuller/fastedit/actions/workflows/ci.yml/badge.svg)](https://github.com/gumuller/fastedit/actions/workflows/ci.yml)

## Features

### Core Editing
- **Syntax highlighting** for 20+ languages (C#, JavaScript, TypeScript, Python, Java, C/C++, Rust, Go, HTML, CSS, XML, JSON, YAML, TOML, INI, SQL, PowerShell, Shell/Bash, Dockerfile, Markdown)
- **Hex editor** with virtualized scrolling for large binary files
- **Tabbed editing** with full session restore (cursor position, scroll offset)
- **Find & Replace** (Ctrl+F / Ctrl+H) with match case, whole words, and regex
- **Find in Files** (Ctrl+Shift+F) — search across all files in the open folder
- **Go to Line** (Ctrl+G)
- **Auto-complete** (Ctrl+Space) — language keywords + document words
- **Command Palette** (Ctrl+Shift+P) — fuzzy-search all commands

### Developer Productivity
- **JSON/XML Pretty Print & Minify** — format or compact structured data instantly
- **Code Folding** — collapse/expand code blocks (brace-based, XML, and indent-based for Python)
- **Bracket/Brace Matching** — automatic highlighting of matching pairs
- **Occurrence Highlighting** — select a word to highlight all occurrences
- **Select Next/All Occurrences** (Ctrl+D / Ctrl+Shift+L) — jump through matches
- **Indent Guides** — visual indentation level lines
- **Bookmarks** — toggle (Ctrl+F2), navigate next/prev (F2 / Shift+F2)
- **Line Operations** — duplicate line (Ctrl+Shift+D), move line up/down (Alt+↑/↓)
- **Split Editor** (Ctrl+\\) — view the same file in two panes
- **Rectangular Selection** — Alt+drag for column editing
- **Undo/Redo** (Ctrl+Z / Ctrl+Y)

### Text Tools
- **Case Transformations** — UPPERCASE, lowercase, Title Case, Invert Case
- **Line Tools** — remove duplicates, sort ascending/descending, trim whitespace
- **Indentation Conversion** — tabs ↔ spaces
- **Encode/Decode** — Base64, URL encoding
- **Checksums** — MD5, SHA-1, SHA-256, SHA-512 (shown in status bar)
- **Macro Recording/Playback** — record editor actions and replay N times

### Debugging & File Analysis
- **Built-in Terminal** (Ctrl+\`) — run commands without leaving the editor
- **Log File Tailing** — auto-reload files when modified (View → Auto-Reload)
- **Side-by-Side File Compare** — visual diff with color-coded changes (View → Compare Files)
- **Line Filters** (Ctrl+L) — color-coded text/regex filters with include/exclude modes, show-only-filtered-lines toggle, save/load filter sets (inspired by TextAnalysisTool.NET)
- **Hex Search** (Ctrl+F in hex mode) — search by hex bytes (`FF 00 AB`) or quoted text (`"hello"`)
- **Git Branch Detection** — current branch shown in status bar
- **Hex/Text Mode Toggle** — switch between text and hex views for any file
- **Binary Detection** — automatically opens binary files in hex mode
- **Line Ending Detection & Conversion** — CRLF/LF/CR shown in status bar, convert via Edit menu
- **Encoding Auto-Detection** — BOM, UTF-8, UTF-16 LE/BE detected automatically; round-trip preserving encoding on save
- **Encoding Picker** — re-read files with different encodings (UTF-8, UTF-16, ASCII, ISO-8859-1, Windows-1252)

### UI & Theming
- **Windows 11 Fluent Design** with Mica backdrop
- **12 Built-in Themes** — Dark, Light, Nord, RetroGreen, Dracula, Monokai, One Dark, Solarized Dark, Solarized Light, Tokyo Night, Tokyo Night Storm, Tokyo Night Day
- **Custom Themes** — drop JSON files in `%AppData%/FastEdit/Themes/`
- **Document Minimap** — scrollable code overview sidebar
- **Zoom** — Ctrl+Plus/Minus/0 or Ctrl+Scroll
- **Word Wrap & Whitespace** toggles
- **File Explorer Sidebar** with folder tree

### File Management
- **Drag & Drop** files and folders
- **Explorer Integration** — optional per-user **Edit with FastEdit** command, including portable builds
- **Recent Files** menu (last 10)
- **Save As** (Ctrl+Shift+S)
- **Print** (Ctrl+P) — print current document
- **Session Restore** — reopens your tabs with cursor positions on restart
- **Named Sessions** — save/load multiple session profiles
- **Auto-Save & Crash Recovery** — periodic backup with recovery on unclean shutdown
- **Workspaces** — multi-root folder projects with `.fastedit-workspace` files

## Keyboard Shortcuts

| Action | Shortcut |
|---|---|
| New File | Ctrl+N |
| Open File | Ctrl+O |
| Save | Ctrl+S |
| Save As | Ctrl+Shift+S |
| Close Tab | Ctrl+W |
| Find | Ctrl+F |
| Replace | Ctrl+H |
| Find in Files | Ctrl+Shift+F |
| Go to Line | Ctrl+G |
| Command Palette | Ctrl+Shift+P |
| Auto-Complete | Ctrl+Space |
| Duplicate Line | Ctrl+Shift+D |
| Move Line Up/Down | Alt+↑/↓ |
| Toggle Bookmark | Ctrl+F2 |
| Next/Prev Bookmark | F2 / Shift+F2 |
| Split Editor | Ctrl+\\ |
| Line Filters | Ctrl+L |
| Toggle Terminal | Ctrl+\` |
| Zoom In/Out | Ctrl+Plus/Minus |
| Reset Zoom | Ctrl+0 |
| Print | Ctrl+P |
| Select Next Occurrence | Ctrl+D |
| Select All Occurrences | Ctrl+Shift+L |

## File Explorer Context Menu

Open **File → Settings → Integration**, check **Edit with FastEdit (this copy)**,
and save. Right-click a file and choose **Edit with FastEdit**. On Windows 11,
choose **Show more options** first.

The setting applies to your Windows account, needs no administrator privileges,
and does not change default file associations. Uncheck it and save to hide the
entry for your account, including the entry supplied by an installed build.
Portable copies are supported; after moving one, enable integration again from
its new location. Merely opening or saving unrelated settings does not register
or disable a different copy.

The installer supplies the classic entry for all users. Uninstall removes its
machine-wide registration and the current account's matching per-user override,
without deleting a command that points at another portable copy. Other Windows
accounts can disable their own overrides through Settings before uninstalling.

## Installing (Signed Builds)

Releases are signed with a **self-signed certificate** (no cost, trusted once). On first install, Windows SmartScreen will show an "unknown publisher" warning unless you import the public certificate.

**One-time setup (recommended for regular users):**

1. Download `FastEdit-SelfSigned.cer` from the [latest release](https://github.com/gumuller/fastedit/releases/latest).
2. In PowerShell:
   ```powershell
   Import-Certificate -FilePath .\FastEdit-SelfSigned.cer `
     -CertStoreLocation Cert:\CurrentUser\TrustedPublisher
   Import-Certificate -FilePath .\FastEdit-SelfSigned.cer `
     -CertStoreLocation Cert:\CurrentUser\Root
   ```
3. After this, all FastEdit builds signed with this certificate run without SmartScreen or UAC warnings.

**Without the import:** click "More info" → "Run anyway" on the SmartScreen dialog. The signature still verifies file integrity — you can confirm the publisher is `FastEdit Self-Signed` in the file's Properties → Digital Signatures tab.

Verify the cert thumbprint of any downloaded `.cer` matches the one printed in the [release notes](https://github.com/gumuller/fastedit/releases/latest) before importing.

## Automated Builds and Tests

GitHub Actions is the default build and validation path; a local build is not
required. The [CI workflow](https://github.com/gumuller/fastedit/actions/workflows/ci.yml)
runs directly on pushes to `master`, without requiring pull requests.

| Trigger | Validation and output |
|---|---|
| Push to `master` | Native x64 and ARM64 builds, all unit/functional tests, desktop UI smoke tests, and unsigned installer/portable artifacts |
| Nightly at 03:00 UTC | Native builds, all unit/functional tests, and the full desktop E2E suite |
| **Run workflow** | Full E2E by default; uncheck `full_ui` for smoke only. Produces unsigned packages after checks pass |
| Push a `vX.Y.Z` tag | Full validation, then signed packaging and GitHub release publication |

Desktop tests use FlaUI/UIA3 against the actual self-contained x64 application on
a GitHub-hosted `windows-2022` runner. Smoke tests
exercise editing/saving, Replace All, and UTF-8 text/hex round trips. Full E2E also
checks every built-in theme, theme persistence, tabs and unsaved edits after a
clean restart, autosave recovery after a process crash, and enabling, invoking,
and disabling the Explorer file verb through Settings. The application and test
files use paths with spaces to exercise shell argument quoting. UI tests run serially
within the desktop. Unit/functional tests and compilation run natively on both
`windows-2022` (x64) and `windows-11-arm` (ARM64).
Unit/functional test classes run serially so unrelated tests do not contend with
the bounded waits in asynchronous, blocking-I/O, and WPF dispatcher tests.
Concurrency within individual tests remains enabled.

Native ARM64 desktop input is not currently gated: the hosted Windows 11 ARM
image displays a first-logon privacy screen that blocks the app, reproduced in
our CI and tracked in
[actions/runner-images#14069](https://github.com/actions/runner-images/issues/14069).
Enabling ARM64 desktop coverage requires a fixed hosted image or a dedicated
interactive ARM64 runner; the tests do not dismiss OS consent screens or kill
unrelated system processes.

Each run uploads functional results/coverage and desktop TRX reports, screenshots,
UI trees, application logs, and the synthetic test profile. The full theme test
also captures each theme for visual inspection; these are not pixel-baseline
visual regression tests. Packaging also exercises the x64 installer's Explorer
registration and uninstall ownership in a disposable VM. Other installer UI,
native ARM64 installation, and manual usability/high-DPI checks are not covered.

Packaging downloads the CI-built applications after both native functional
suites and x64 desktop testing pass, then uses `deploy\build.ps1 -PackageOnly`
rather than recompiling them. Ordinary CI does not increment `build.counter` or
publish a release. It also exercises signing on a disposable copy with a one-day
test certificate, without accessing the release private key or signing the
unsigned package artifacts. Test-certificate trust is installed only on the
isolated hosted VM, and the test certificate and private key are removed afterward.

### Signed Releases

Configure the GitHub Actions **release** environment with the existing signing
certificate as a password-protected PFX using these secrets:

- `FASTEDIT_SIGNING_PFX_BASE64`: the base64-encoded PFX, including its private key.
- `FASTEDIT_SIGNING_PFX_PASSWORD`: the PFX password.

Configure required reviewers on that environment if release approval is desired.
Never commit the PFX or its password. The tag workflow fails explicitly if the
certificate is missing or invalid; it never creates a replacement signing key.

For a release, increment `build.counter` once, commit and push that change to
`master`, then push the matching tag (for example, counter `18` means `v1.1.18`).
The tag must match the tracked version. The release job waits for both
architectures' functional checks and the full x64 UI suite, signs the built
applications and installers, verifies their signatures, uploads all five assets
to a draft, and only then publishes it.

## Optional Local Development

```bash
# Clone the repository
git clone https://github.com/gumuller/fastedit.git
cd fastedit

# Restore and build
dotnet restore
dotnet build --configuration Release

# Run
dotnet run --project src/FastEdit

# Run unit and functional tests (does not interact with your desktop)
dotnet test --configuration Release
```

Ordinary builds use the version in `build.counter` without modifying the tracked
file. Release packaging must select a version explicitly:

```powershell
# Increment build.counter exactly once, then use that version for every package
.\deploy\build.ps1 -IncrementBuildCounter

# Or package a supplied version without changing build.counter
.\deploy\build.ps1 -Version 1.2.0
```

The desktop test project is intentionally separate from `FastEdit.sln`, so
ordinary `dotnet test` never drives your desktop. To debug desktop tests locally,
use a dedicated unlocked Windows account with no existing `%AppData%\FastEdit`
directory or running FastEdit process:

```powershell
$env:FASTEDIT_UI_TESTS = "1"
$env:FASTEDIT_UI_APP = "C:\path\to\published\FastEdit.exe"
dotnet test .\tests\FastEdit.UiTests\FastEdit.UiTests.csproj -c Release
```

The harness refuses existing profiles, owns and removes only its newly created
test profile and temporary documents, and keeps diagnostics in `TestResults`.
An interactive desktop is required; a Windows service/session-0 runner is not
suitable. Local builds/tests and manual UI checks remain optional.

## Requirements

- .NET 8.0 SDK
- Windows 10/11

## Project Structure

```
FastEdit.sln
├── src/
│   ├── FastEdit/              # WPF application
│   │   ├── Helpers/           # FormatHelper, CompletionHelper, GitHelper, etc.
│   │   ├── Infrastructure/    # CommandRegistry, BindingProxy, Converters
│   │   ├── Services/          # FileService, ThemeService, SettingsService
│   │   ├── SyntaxHighlighting/ # Custom .xshd definitions (YAML, Rust, Go, etc.)
│   │   ├── ViewModels/        # MVVM ViewModels
│   │   └── Views/             # MainWindow, EditorHost, Dialogs, Controls
│   ├── FastEdit.Core/         # Core engine (hex editor, binary detection)
│   └── FastEdit.Theming/      # Theme definitions and loader
└── tests/
    ├── FastEdit.Tests/        # Unit and functional tests
    └── FastEdit.UiTests/      # Isolated desktop smoke and E2E tests
```

## Custom Themes

Create a JSON file in `%AppData%/FastEdit/Themes/` with this structure:

```json
{
  "Name": "MyTheme",
  "DisplayName": "My Custom Theme",
  "IsDark": true,
  "Colors": {
    "WindowBackground": "#1E1E1E",
    "WindowForeground": "#D4D4D4",
    "EditorBackground": "#1E1E1E",
    "EditorForeground": "#D4D4D4",
    "Accent": "#007ACC"
  },
  "SyntaxColors": {
    "Keyword": "#569CD6",
    "String": "#CE9178",
    "Comment": "#6A9955",
    "Number": "#B5CEA8",
    "Type": "#4EC9B0"
  }
}
```

## License

MIT
