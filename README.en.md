<p align="center"><img src="src/Edamichi/Assets/Edamichi.png" width="96" alt=""></p>

<h1 align="center">Edamichi</h1>

<p align="center">A lightweight Git client for Windows that lets you check the result of a merge or rebase before you run it.<br>Light, fast and easy to find your way around. The UI is available in English and Japanese.</p>

<p align="center">
  <a href="https://github.com/kleusbalut/Edamichi/releases"><img src="https://img.shields.io/github/v/release/kleusbalut/Edamichi?label=release" alt="release"></a>
  <a href="https://github.com/kleusbalut/Edamichi/actions/workflows/ci.yml"><img src="https://github.com/kleusbalut/Edamichi/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-blue" alt="Windows">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
  <a href="https://ko-fi.com/kleusbalut"><img src="https://img.shields.io/badge/Ko--fi-support-FF5E5B?logo=ko-fi&logoColor=white" alt="Ko-fi"></a>
</p>

<p align="center"><a href="README.md">日本語</a> | <b>English</b></p>

![All commits (dark theme)](docs/screenshots/en/history.png)

> All repositories, people and pull requests in the screenshots are fictional.

The name *Edamichi* (枝道) is Japanese for a side path that branches off a main road — a reminder that choosing where your branch goes should never be confusing.

> **Language:** the user interface is available in English and Japanese. On first launch Edamichi uses Japanese if Windows is set to Japanese, and English otherwise. You can change it in Settings → Appearance → Language (takes effect after a restart).

## Highlights

### Check a merge or rebase before you run it

This dialog exists to answer the question *"When I follow main, which side do I merge (or rebase) from?"*.
First choose the **goal** (bring the other branch's latest changes in / put the current branch into the other one), then the **method** (merge / rebase). Edamichi then plays an animation, built from your real commits, of what will happen when you press the button.

- Only **the current branch moves**. The side that doesn't change is marked 🔒 "unchanged"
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
- **Dark / light** themes and two layouts (stacked / three columns)
- If a required tool (git, gh, WebView2) is missing, Edamichi explains how to install it

![Tab groups](docs/screenshots/en/tab-groups.png)

| Repository folders (new tab) | File browser |
|---|---|
| ![Repository folders](docs/screenshots/en/repo-folders.png) | ![File browser](docs/screenshots/en/files.png) |

| Quick launch | Light theme |
|---|---|
| ![Quick launch](docs/screenshots/en/quick-launch.png) | ![Light theme](docs/screenshots/en/history-light.png) |

## Requirements

| | |
|---|---|
| OS | Windows 10 / 11 (x64) |
| Required | [Git for Windows](https://git-scm.com/download/win) (`winget install --id Git.Git -e`) |
| Optional | [GitHub CLI](https://cli.github.com/) — sign-in to GitHub, pull requests / issues, creating repositories (`winget install --id GitHub.cli -e`) |
| Optional | Microsoft Edge WebView2 Runtime — rendering PR / issue bodies (preinstalled on Windows 11) |
| Runtime | The small build needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0); the self-contained build does not |

If something is missing, Edamichi shows how to install it at startup (also available from Settings → ツール・その他 → 必要なツールを確認…).

## Installation

Download a zip from [Releases](https://github.com/kleusbalut/Edamichi/releases), extract it anywhere and run `Edamichi.exe`. There is no installer and nothing is written to the registry.

- `Edamichi-<version>-win-x64.zip` — small build (needs the .NET 8 Desktop Runtime)
- `Edamichi-<version>-win-x64-self-contained.zip` — runtime included

Pass a repository folder as an argument to open it (`Edamichi.exe C:\src\my-app`).

To build from source or run the tests, see the [developer guide](docs/DEVELOPMENT.en.md).

## Data and privacy

- Settings are stored in `%APPDATA%\Edamichi\settings.json` (open tabs, recent repositories, window position, display options), unsent review comments in `%APPDATA%\Edamichi\pending-reviews.json`, and the WebView2 working folder in `%LOCALAPPDATA%\Edamichi\WebView2`
- If a settings folder from the app's former name (`%APPDATA%\Sprig`) exists, its contents are copied to `%APPDATA%\Edamichi` on first launch
- GitHub tokens are never stored (they are obtained from gh each time and kept in memory only). Git authentication is handled by Git Credential Manager as usual
- Network access goes only to the remotes you operate on (git) and to GitHub (API, avatars, gitignore templates). External images embedded in PR / issue bodies are fetched to display them. Edamichi itself sends no usage data (no telemetry)
- Passwords or tokens embedded in remote URLs are masked on screen

## Features

| Area | Features |
|---|---|
| History (all commits) | Graph with colored lanes for every branch, branch / tag badges, commit search (Ctrl+F filters the list, × / Esc clears), commit details, changed files and diff (click an author to filter by them; click «<…>» to reveal the email). Absolute dates in the list; click the date in the details to toggle relative / absolute |
| Layout | **A stacked** (details and diff below the list, default) / **B three columns** (to the right, for wide monitors). Toggle at the right end of the toolbar or with Ctrl+L. Splitter positions are saved per layout |
| Local changes | Unstaged / staged lists (grouped by folder, folders first), double-click / Enter to stage or unstage, display mode **file name first / full path / folder tree** (from 「表示 ▾」 above the list or in Settings, chosen with icons and previews; also used for a commit's changed files; tree folders open and close with ▸ or ← →; selecting a folder stages / unstages / discards everything in it), **stage / unstage / discard by hunk or by line** (Shift/Ctrl+click to select lines), commit (Ctrl+Enter, or Enter if you prefer), amend |
| Diff | **Each hunk is framed** (unified and side-by-side). For Markdown, HTML, SVG and images, 「プレビュー」 shows the file itself instead of the diff (as of the commit, or the working folder for local changes; images start in preview). Toggle unified / side-by-side at the top right; the choice is remembered everywhere. Side-by-side wraps long lines. Right-click a line to copy that line / change block / hunk (new, old or patch format) |
| Sidebar | Branches (feature/xxx shown as folders), remotes, tags, stashes, worktrees, ↑↓ (ahead / behind), filter. Right-click folders and headings to expand / collapse everything below |
| Branches | Checkout (double-click), create, rename, delete (including remote), merge, rebase. **Pin** (「上部にピン留め」 at the top of the right-click menu keeps it at the top of the sidebar; remote branches go to the top of their remote) |
| Files | 「ファイル」 in the sidebar (Ctrl+5). Shows the repository's files as a **folder tree** (tracked files and untracked files that are not ignored), with M / A / U marks for uncommitted changes (folders too). Filter by file name or path; the selected file is shown with line numbers (UTF-8 / Shift-JIS, binaries are not shown). **Markdown, HTML, SVG and images are previewed** as they look (switch to 「ソース」 for the source). Markdown is converted locally, relative images and CSS come from the same version of the repository, and scripts in HTML are not run. Right-click a commit → 「この時点のファイルを表示」 to browse the files as of that commit |
| Merge / rebase | Choose the goal first (**follow the other branch** / **deliver the current branch into the other one**), then the method (merge / rebase, --no-ff / --squash) and see **an animated preview made from your real commits** (only the current branch moves; rebased commits get new SHAs; pushed commits need a force push). Key results are shown as chips (commit +1, SHAs change, predicted conflicts via git merge-tree, …). Rebasing the other branch is blocked. With animation turned off in Settings, only the final state is shown |
| Conflicts | Local changes open automatically with a resolver per file. Choose ours / theirs / both per block, take a whole file from either side, keep or delete for modify/delete conflicts. What "ours" and "theirs" mean (they swap during a rebase) is explained in plain words. A banner shows the remaining count and continue / commit merge / abort |
| Divergence helper | A dedicated screen when a fast-forward is impossible or a push is rejected. After fetching, it lists local-only and remote-only commits, matches equal changes (patch-id) and messages, and tells **ordinary divergence / history rewritten on the remote / history rewritten locally** apart, then recommends an action. The previous state is recorded as a stash named 「Edamichi 退避: branch @ SHA」 (no extra branches; right-click the stash → restore the branch), uncommitted changes are stashed temporarily, and the operation can be undone. Force pushes stop if the remote changed since it was checked |
| Undo a commit | Right-click a commit → 「このコミットを取り消す」. Revert and reset (keep / drop changes) side by side with an animated comparison (revert recommended for pushed commits; resetting a pushed commit warns about force pushing) |
| Worktrees | 「Worktree」 in the sidebar (git worktree list). Double-click to open in a tab, add (existing / new branch; also from branch / commit context menus and quick launch), remove, unlock, prune. Branches checked out in another worktree are marked ⧉ and open that worktree instead of switching |
| GitHub | When origin is on GitHub (github.com / GitHub Enterprise), Pull Requests and Issues appear in the sidebar. Lists (open / closed / all, infinite scroll, **search across GitHub**, sort by updated / created / number), **issue templates** (Markdown templates and issue forms), details (body, comments, PR files and diffs), create (PR title and description drafted from commits; pushes first if needed), edit, comment, close / reopen, check out a PR branch, **merge PRs** (merge commit / squash / rebase, with CI and approvals). **Bodies and comments look like on GitHub**, and editors have write / preview tabs. **My work** (authored / review requested / assigned), **CI checks**, **PR number badges on branches**. **Reviews**: right-click a line in the changed files → comment, queue comments and send them together (unsent comments are saved and survive restarts). **Auto refresh** at the auto-fetch interval |
| GitHub accounts | Account icon at the right of the title bar. **Per-repository account** and **default account** (one per host). Used for PR / issue tokens, creating repositories with gh, and the username for git authentication (without changing repository config files). **Sign in through the browser** (a one-time code is shown and the browser opens; no terminal) |
| Commit author | Name and email for commits, merges, rebases, tags and so on come from the GitHub account used for the repository (passed as `-c user.name=… -c user.email=…`; config files are untouched). With several accounts you can pick another one **for this commit only** |
| Notification center | Bell in the title bar. Collects **replies to PRs / issues you created or commented on, mentions and review requests** for all signed-in accounts from GitHub notifications, with an unread badge. Opening one marks it read and shows it in the app if the repository is open, otherwise in the browser. Can be turned off |
| Remotes | Fetch, pull (merge / rebase, allow fast-forward / --ff-only, **with a preview**), push (remote branch name, -u, --follow-tags, --force-with-lease). ↓↑ commit counts on the pull / push buttons |
| Auto fetch | Periodically fetches the upstream of the checked-out branch (every 5 minutes by default; configurable or off). No credential prompts; results go to the status bar. **Scope: all open tabs / only the visible tab** |
| New repositories | Opening a folder that is not a Git repository offers **git init**. **.gitignore is created from the official GitHub templates (github/gitignore) chosen by what the folder contains**. **Remote setup**: create a repository on GitHub with gh / pick an existing one / enter a URL. **Remote management**: change URLs (including a separate push URL), rename, remove. Passwords and tokens in URLs are masked |
| Checkout | Double-click a commit to check out its branch (choose if there are several; create a tracking branch for remote-only ones). If local changes block switching, choose stash first / stash and re-apply after switching / discard |
| Tabs | Integrated into the title bar. Drag empty space to move the window, right-click for the system menu. Reorder by dragging, 「+」 / Ctrl+T for a new tab. **Tab groups** (right-click a tab → add to a new group, name and 9 colors, click the label to collapse, drag tabs in and out; restored next time) |
| Settings | Pages on the left (Appearance / Repository folders / Fetch and pull / Input / Merge and rebase / GitHub / Tools and more). Language (English / Japanese), theme (dark / light), how changed files are listed, whether the quick launch box is shown in the title bar, and more. In the Japanese UI you can also choose whether Git terms are shown in English or katakana |
| Repository folders | Register the folders where you keep repositories (several are fine; 「フォルダを追加…」 on the new tab or in settings). Edamichi looks for Git repositories up to 4 levels deep and **shows them as a folder tree on the new tab** (filter by name, double-click / Enter to open, right-click for Explorer, rescan and remove). The last results appear immediately while it rescans in the background |
| Quick launch | Ctrl+P. Search and run branch switching, remote branches, merge / rebase, commands, commits, tags, tabs, recent repositories and repositories in your repository folders from one box. Start with `>` for commands only. The box in the title bar can be hidden in settings (Ctrl+P still works) |
| Errors | Failures are shown in red in the status bar. Common ones are explained in plain words with details and a fix button (e.g. push rejected → pull; changes would be overwritten → stash) |
| Tool check | At startup, checks for git, the GitHub CLI (gh) and the WebView2 runtime, and shows an install guide (winget commands, download pages) for anything missing |
| Other | Icons on right-click menu items, stash, merge / rebase in progress banners (continue / abort), clone, open in Explorer / terminal / browser, open folders by drag and drop, automatic detection of file changes, restore the previous tabs, collapsible sidebar (Ctrl+B) |

Japanese file names, Japanese commit messages and diffs of Shift-JIS files are supported.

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

## Contributing

Building, testing, recreating screenshots and the folder layout are described in [docs/DEVELOPMENT.en.md](docs/DEVELOPMENT.en.md). Bug reports and feature requests are welcome in [Issues](https://github.com/kleusbalut/Edamichi/issues).

## License

[MIT](LICENSE)

Git is a trademark of the Software Freedom Conservancy, and GitHub is a trademark of GitHub, Inc. Edamichi is not affiliated with or endorsed by them.
