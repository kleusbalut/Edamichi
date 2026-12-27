<p align="center"><img src="src/Edamichi/Assets/Edamichi.png" width="96" alt=""></p>

<h1 align="center">Edamichi</h1>

<p align="center">A lightweight Git client that lets you check the result of a merge or rebase before you run it.<br>Light, fast and easy to find your way around. Runs on Windows, Mac and Linux (the Mac and Linux versions are experimental). The UI is available in English and Japanese.</p>

<p align="center">
  <a href="https://github.com/kleusbalut/Edamichi/releases"><img src="https://img.shields.io/github/v/release/kleusbalut/Edamichi?label=release" alt="release"></a>
  <a href="https://github.com/kleusbalut/Edamichi/actions/workflows/ci.yml"><img src="https://github.com/kleusbalut/Edamichi/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-blue" alt="Windows | macOS | Linux">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
  <a href="https://ko-fi.com/kleusbalut"><img src="https://img.shields.io/badge/Ko--fi-support-FF5E5B?logo=ko-fi&logoColor=white" alt="Ko-fi"></a>
</p>

<p align="center"><a href="README.md">日本語</a> | <b>English</b></p>

![All commits (dark theme)](docs/screenshots/en/history.png)

> All repositories, people and pull requests in the screenshots are fictional.

The name *Edamichi* (枝道) is Japanese for a side path that branches off a main road — a reminder that choosing where your branch goes should never be confusing.

> **Language:** the user interface is available in English and Japanese. On first launch Edamichi uses Japanese if your OS is set to Japanese, and English otherwise. You can change it in Settings → Appearance → Language (takes effect after a restart on Windows, and immediately on Linux and Mac).

## Highlights

### Check a merge or rebase before you run it

This dialog exists to answer the question *"When I follow main, which side do I merge (or rebase) from?"*.
First choose the **goal** (bring the other branch's latest changes in / put the current branch into the other one), then the **method** (merge / rebase). Edamichi then plays an animation, built from your real commits, of what will happen when you press the button.

- Only **the current branch moves**
- For a rebase, you see your commits being re-created with **new SHAs**, and a warning when they were already pushed and **a force push will be needed**
- Commit count changes, SHA changes and predicted conflicts (git merge-tree) are summarized as chips
- Combinations that would rebase a shared branch (main) are blocked

| Follow × rebase | Follow × merge |
|---|---|
| ![Rebase preview](docs/screenshots/en/rebase-preview.gif) | ![Merge preview](docs/screenshots/en/merge-preview.gif) |

**Pull** uses the same preview: pick merge / rebase and how to handle fast-forwards, and the result is shown.

![Pull preview](docs/screenshots/en/pull.png)

### Compare ways to undo a commit

Right-click a commit → 「このコミットを取り消す」 (Undo this commit) shows **revert** (add a commit that cancels the change; the original stays) and **reset** (move the branch back; the commit leaves the history) side by side, with an animation of how the history will look. Revert is recommended for pushed commits and reset for local-only ones, and resetting a pushed commit warns that a force push will be required.

![Undo a commit](docs/screenshots/en/undo.png)

### Local changes that are easy to read

Changed files are grouped by folder (folders first), and you can choose how they are listed: **file name first / full path / folder tree**. Each option comes with an icon and a live preview of the actual layout, so you can see the difference before choosing. In the tree you can stage a whole folder at once.
Diffs **draw a frame around each hunk**, and you can stage / unstage / discard by hunk or by line.

![Local changes (tree view and hunk frames)](docs/screenshots/en/changes.png)

<p><img src="docs/screenshots/en/file-modes.png" width="520" alt="Choosing how changed files are listed (icons and previews)"></p>

### GitHub pull requests and issues inside the app

Lists, search, bodies rendered like on GitHub, comments, reviews (queue line comments and send them together), CI checks, and merging PRs. Sign-in uses the browser login of the GitHub CLI (gh); **Edamichi never stores your token**. You can use different accounts per repository.

![Pull request](docs/screenshots/en/pull-request.png)

### And more

- **Tab groups** — group tabs under a name and color, click the label to collapse
- **Repository folders** — register the folders where you keep your repositories (as many as you like) and open any Git repository inside them from a tree on the new tab or from quick launch
- **File browser** — browse the repository's files as a folder tree and view their contents (working folder or any commit)
- **Pinned branches** — keep the branches you use most at the top of the sidebar
- **Quick launch (Ctrl+P)** — switch branches, merge, run commands, find commits and recent repositories from one box
- **Worktrees** — check out another branch in another folder at the same time and open it in a tab
- **Divergence helper** — when a fast-forward is impossible or a push is rejected, it detects whether history was rewritten and suggests what to do
- **Conflict resolution** — pick ours / theirs / both per block, with a plain explanation of what "ours" and "theirs" mean in the current operation
- **English or Japanese UI**, with a short explanation when you hover over a Git term
- **Dark / light** themes and two layouts (stacked / three columns; three columns is Windows only)
- Checks for the tools it needs (git, gh, WebView2) at startup and explains how to install anything missing (Windows version)

![Tab groups](docs/screenshots/en/tab-groups.png)

| Repository folders (new tab) | File browser |
|---|---|
| ![Repository folders](docs/screenshots/en/repo-folders.png) | ![File browser](docs/screenshots/en/files.png) |

| Quick launch | Light theme |
|---|---|
| ![Quick launch](docs/screenshots/en/quick-launch.png) | ![Light theme](docs/screenshots/en/history-light.png) |

## Requirements

| | Windows | Mac (experimental) | Linux (experimental) |
|---|---|---|---|
| OS | Windows 10 / 11 (x64) | macOS 12 or later (Apple Silicon) | x64 |
| Required | [Git for Windows](https://git-scm.com/download/win) (`winget install --id Git.Git -e`) | git (`xcode-select --install` or `brew install git`) | git, libicu and fontconfig (most desktop environments include libicu and fontconfig) |
| Optional | [GitHub CLI](https://cli.github.com/) (`winget install --id GitHub.cli -e`)<br>Microsoft Edge WebView2 Runtime (preinstalled on Windows 11) | [GitHub CLI](https://cli.github.com/) (`brew install gh`) | [GitHub CLI](https://cli.github.com/) |

- The GitHub CLI is used for sign-in to GitHub, pull requests / issues and creating repositories
- WebView2 is used by the Windows version to render PR / issue bodies
- You don't need to install .NET (the .NET 10 runtime is included)

If something is missing, the Windows version shows how to install it at startup (also available from Settings → Tools and more → Check required tools…).

## Installation

Download the file for your OS from [Releases](https://github.com/kleusbalut/Edamichi/releases).

On every OS, "Update available" appears in the title bar when a new version comes out. Click it to see what's new, then choose "Update and restart" (Edamichi never updates on its own; you can also turn the check off or check now in Settings → Updates).

### Windows

Use one of these:

- `Edamichi-<version>-Setup.exe` — installer. You can choose where to install it (default `%LOCALAPPDATA%\Programs\Edamichi`; no administrator rights needed). Uninstall it from Windows Settings → Apps → Installed apps → Edamichi
- `Edamichi-<version>-win-x64-portable.zip` — portable build. Extract it anywhere and run `Edamichi.exe`

> [!NOTE]
> For releases without a code signature, the first time you run Edamichi, Windows SmartScreen may show "Windows protected your PC". Click "More info" → "Run anyway" to start it. If you are unsure, make sure you downloaded it from this repository's Releases page, or build it from source.

Pass a repository folder as an argument to open it (`Edamichi.exe C:\src\my-app`).

### Linux (x64) — experimental

Download `Edamichi-<version>-linux-x64.AppImage` from the Releases page, make it executable with `chmod +x`, and run it. It has the same features as the Mac version.

### Mac (Apple Silicon) — experimental

There is a version for Macs with Apple Silicon. Extract `Edamichi-<version>-macos-arm64.zip` from the Releases page, move `Edamichi.app` to the Applications folder, and open it. It isn't notarized by Apple, so the first time you need to allow it in System Settings → Privacy & Security → Open Anyway.

It covers everyday git work (history, diffs, line staging, conflict resolution, stashes, merge / rebase preview, undoing commits, worktrees, submodules, resolving divergence), and GitHub pull requests, issues, notifications and account switching, with tabs, quick launch and settings. See [macOS version](docs/DEVELOPMENT.en.md#macos-version-experimental-apple-silicon) in the developer guide.

To build from source or run the tests, see the [developer guide](docs/DEVELOPMENT.en.md).

## Data and privacy

- Settings (open tabs, recent repositories, window position, display options) are stored in `settings.json` and unsent review comments in `pending-reviews.json`, in this folder:
  - Windows: `%APPDATA%\Edamichi`
  - Mac: `~/Library/Application Support/Edamichi`
  - Linux: `~/.config/Edamichi`
- The Windows version keeps the WebView2 working folder in `%LOCALAPPDATA%\Edamichi\WebView2`
- GitHub tokens are never stored (they are obtained from gh each time and kept in memory only). Git authentication is handled as usual by the credential helper configured in git (Git Credential Manager with Git for Windows)
- Network access goes only to the remotes you operate on (git) and to GitHub (API, avatars, gitignore templates). The Windows version fetches external images embedded in PR / issue bodies to display them (the Linux and Mac versions show them as links). Edamichi itself sends no usage data (no telemetry)
- Passwords or tokens embedded in remote URLs are masked on screen

## Features

The full list of features by screen is in [Features (docs/FEATURES.en.md)](docs/FEATURES.en.md).

## Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+O / Ctrl+T / Ctrl+W / Ctrl+Tab | Open repository / new tab / close tab / next tab |
| Ctrl+1 / Ctrl+2 | Local changes / all commits |
| Ctrl+3 / Ctrl+4 | Pull requests / issues (GitHub repositories) |
| Ctrl+5 | Files (file browser) |
| F5 (Ctrl+R) | Refresh (also the list and the open item on PR / issue screens) |
| Ctrl+F | Search commits (filters as you type; Enter next, Shift+Enter previous, Esc clear) |
| Ctrl+L | Toggle layout (stacked ⇔ three columns) |
| Ctrl+P | Quick launch |
| Ctrl+B | Collapse the sidebar |
| J / K | Down / up in the commit list |
| Alt+↓ / Alt+↑ | Next / previous hunk in a diff |
| Ctrl+Shift+F / L / P | Fetch / pull / push |
| Ctrl+Shift+S / B | Stash / create branch |
| Ctrl+Enter | Commit or send a comment (can be changed to Enter; Shift+Enter for a new line). In dialogs it confirms from any field |
| F1 | List of shortcuts |

The table shows the keys of the Windows version. The Linux and Mac versions differ as follows (the F1 list shows the keys for your OS):

- On a Mac, use ⌘ instead of Ctrl (switching tabs is still Ctrl+Tab, and refresh is ⌘R)
- Next / previous hunk in a diff is F7 / Shift+F7
- There is no layout toggle (Ctrl+L) or sidebar collapsing (Ctrl+B)
- Enter in the commit search box moves to the commit list instead of the next / previous match
- In dialogs, Ctrl+Enter works only in Markdown fields such as descriptions and comments

## Contributing

Building, testing, recreating screenshots and the folder layout are described in [docs/DEVELOPMENT.en.md](docs/DEVELOPMENT.en.md), and the UI design rules in [docs/DESIGN.en.md](docs/DESIGN.en.md). Bug reports and feature requests are welcome in [Issues](https://github.com/kleusbalut/Edamichi/issues).

## License

[MIT](LICENSE)

Git is a trademark of the Software Freedom Conservancy, and GitHub is a trademark of GitHub, Inc. Edamichi is not affiliated with or endorsed by them.
