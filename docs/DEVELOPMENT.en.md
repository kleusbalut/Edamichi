# Developer guide

[日本語](DEVELOPMENT.md) | **English**

How to build, test and take screenshots of Edamichi, and how the source is organized. For how to use the app, see the [README](../README.en.md).

Before adding or changing a screen or dialog, read the [UI design guide (DESIGN.en.md)](DESIGN.en.md). It covers colors, wording, which component to use, and a checklist for new screens.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- git ([Git for Windows](https://git-scm.com/download/win) on Windows; `xcode-select --install` or `brew install git` on a Mac)
- (Only to regenerate the icon) Python 3 with Pillow (`pip install pillow`)

Building and testing the Windows version (WPF) requires Windows. To build and run the Linux and Mac versions, see [Linux version](#linux-version-experimental) and [macOS version](#macos-version-experimental-apple-silicon) below.

## Layout

```
Edamichi.sln              Solution (app and tests)
src/Edamichi/             The app (Windows version; WPF / .NET 10)
  Git/                    git CLI wrapper; parsing of log, status and diffs (linked into Edamichi.Core)
  GitHub/                 GitHub API, notifications, accounts (linked into Edamichi.Core)
  Graph/                  Commit graph lane assignment (GraphBuilder; linked into Edamichi.Core) and drawing (GraphCell)
  Views/                  RepoView (main screen), DiffView, sidebar, preview rendering (IntegratePreview). IntegrateScenario and RelativeTime are linked into Edamichi.Core
  Dialogs/                Code-built dialogs (PromptDialog) and others
  Themes/                 Colors.Dark.xaml / Colors.Light.xaml (same keys in both) and Controls.xaml (shared styles)
  Assets/                 App icon
  Localization/           English translations (Strings.en.resx; linked into Edamichi.Core)
  Loc.cs / Terms.cs       UI language, and English / Japanese Git terms with explanations (UI text is written in Japanese; T() swaps only the terms. Linked into Edamichi.Core)
  Settings.cs             Settings (settings.json; linked into Edamichi.Core)
  TermsMarkup.cs          {l:T …} / {l:Tip …} for XAML
src/Edamichi.Core/        Project for the UI-independent code (.NET 10, any OS), shared by the Windows and Linux / macOS versions.
                          Most sources stay in src/Edamichi and are linked into this project (the Windows project excludes them with Compile Remove)
  Views/IntegrateFrames.cs  The preview model (PFrame etc.)
  AppEnv.cs               Startup flags the core needs (test mode etc.; set by the app)
src/Edamichi.Linux/       Linux and macOS versions (experimental; Avalonia / .NET 10). See "Linux version" and "macOS version" below
tests/Edamichi.UiTests/   UI tests that start the app and drive it (FlaUI)
tests/Edamichi.SelfTest/  Headless tests for the git layer, preview calculations and GitHub integration (fake API)
tools/
  build.ps1               Builds the distributable exe
  make-sample-repo.ps1    Creates a fictional repository for screenshots
  ci/screenshots.ps1      Screenshots of the main screens and dialogs to catch regressions (also used in CI)
  protect-repo.ps1        Applies the protection rules for main on GitHub (once, after going public)
  icon/make-icon.py       Generates the icon (.ico / .png)
docs/                     Screenshots and this guide
.github/                  CI (build and self test), release, issue templates, CODEOWNERS, protection rules for main (rulesets/)
```

UI text and code comments are written in Japanese.

## Build and run

```powershell
dotnet build Edamichi.sln                      # build the app and the tests
dotnet run --project src\Edamichi             # run (pass a repository folder to open it)
```

Use `tools\build.ps1` for a distributable exe.

```powershell
.\tools\build.ps1                    # creates dist\Edamichi.exe (small build; ship WebView2Loader.dll alongside)
.\tools\build.ps1 -SelfContained     # runtime included
.\tools\build.ps1 -Out dist2         # a running dist\Edamichi.exe can't be overwritten; use another folder
```

### Build checks

The build reports the following as warnings. CI (environment variable `CI=true`) treats warnings as errors, so a pull request with any of them can't be merged. Run `$env:CI='true'; dotnet build Edamichi.sln` to get the same check locally.

- Unused `using` directives, private members and parameters, unused assignments and unreachable code (rules in `.editorconfig`; coding style preferences are not enforced).
- String comparisons and number/date conversions whose result depends on the OS regional settings (CA1310, CA1305). Pass `StringComparison.Ordinal` to `StartsWith` / `EndsWith`, and `CultureInfo.InvariantCulture` to `Parse`, `ToString` and interpolated `Append` (even `/` and `:` in a date format can turn into other characters under some regional settings).
- Vulnerable dependencies (NuGet Audit, including transitive ones). Only high and critical vulnerabilities fail the build; low and moderate ones stay warnings.

The settings are in `Directory.Build.props`.

## Releases

Pushing a tag such as `v0.2.0` makes GitHub Actions (`.github/workflows/release.yml`) build the Windows, Linux and Mac downloads and attach them to a release. The Windows downloads are built with `tools\pack.ps1`.

- `Edamichi-<version>-Setup.exe` — Windows installer (an Inno Setup wizard picks the install folder, then runs Velopack's Setup.exe inside it)
- `Edamichi-<version>-win-x64-portable.zip` — Windows portable build
- `Edamichi-<version>-full.nupkg`, `-delta.nupkg`, `releases.win.json` and so on — read by the in-app updater (Velopack). Don't rename or delete them

- `Edamichi-<version>-linux-x64.AppImage` and `Edamichi-<version>-macos-arm64.zip` — Linux and Mac versions (experimental). Their update files are `*-linux-*.nupkg`, `releases.linux.json`, `*-osx-*.nupkg`, `releases.osx.json` and so on

The Linux and Mac versions are built by a separate job (`unix`, with `tools/pack-linux.sh` and `tools/pack-mac.sh`). Once the Windows release exists, the `attach` job (`tools/release-attach.ps1`) uploads them and adds rows to the download table. If one of them can't be built, the Windows release still goes out.

### How the downloads work

- **Velopack** (`vpk pack`) builds the update packages, the delta from the previous version, Velopack's Setup.exe and the portable zip. The app uses it at startup (`VelopackApp` in `Program.Main`) and to check for and apply updates (`src/Edamichi.Core/Updates/AppUpdater.cs`). Downloaded updates are never applied automatically at startup
- **Inno Setup** (`installer/Edamichi.iss`) only provides the wizard for choosing the install folder, then runs Velopack's Setup.exe with `--installto <folder> --silent`. It creates no uninstaller; the Apps entry and uninstall come from Velopack. Velopack deletes the whole folder on uninstall, so folders that already contain files can't be chosen. `%LOCALAPPDATA%\Edamichi` holds app data (WebView2, avatars), so the default install folder is `%LOCALAPPDATA%\Programs\Edamichi`
- **Code signing** (SignPath Foundation): set the repository variable `SIGNPATH_ORGANIZATION_ID` and the secret `SIGNPATH_API_TOKEN`, and the release signs the installer and the portable zip with SignPath before attaching them (each release must be approved in SignPath; the workflow waits up to 1 hour). The files to sign are listed in `.signpath/artifact-configuration.xml`. Without these settings, the files are attached unsigned

To build locally, install vpk (`dotnet tool install -g vpk --version 1.2.161`) and Inno Setup 6 (`winget install JRSoftware.InnoSetup`), then run:

```powershell
.\tools\pack.ps1 -Version 0.5.0                       # builds into artifacts\installer
.\tools\pack.ps1 -Version 0.5.1 -PreviousFrom artifacts\installer\feed -Out artifacts\v051 -SkipInstaller   # also builds a delta update
```

```bash
bash tools/pack-linux.sh 0.5.0             # builds into artifacts/linux-app (also works in Git Bash on Windows)
bash tools/pack-mac.sh 0.5.0               # builds into artifacts/mac (macOS only; without vpk, the app can't update itself)
bash tools/ci/update-test.sh 0.5.0 0.5.1   # builds two versions and checks that the old one can update (CI runs this too)
```

To try an update locally, start the installed Edamichi with the environment variable `EDAMICHI_UPDATE_SOURCE` set to the new version's `feed` folder. To check without the UI, run `Edamichi.exe --update-selftest <result file> [--apply]` (it only checks, downloads, and schedules the update for after exit).

The version comes from `Version` in `Directory.Build.props` at the repository root (shared by all projects; bump it before a release) or from the tag.

If `docs/release-notes/<tag>.md` exists, it goes at the top of the release notes. Write images in it by screenshot name (`![…](shot:en-dlg-gitignore)`), and the release shows screenshots taken from the release build (stored under `release-<tag>/` on the `screenshots` branch, not attached to the release). See [docs/release-notes/README.md](release-notes/README.md) (Japanese) for how to write and preview them.

## Repository protection

After making the repository public, run this once (GitHub's free plan cannot apply it to private repositories).

```powershell
.\tools\protect-repo.ps1
```

- No direct pushes, force pushes or deletion of `main`. Merging needs a pull request, approval from a code owner (`.github/CODEOWNERS`) and a passing CI (`build`).
- Admins can merge their own pull requests without approval (GitHub does not let you approve your own pull request).
- Only admins can create, move or delete release tags (`v*`), since pushing a tag signs and publishes a release. (Release Please creates tags with an admin's token, `RELEASE_PLEASE_TOKEN`.)
- Pull requests from outside contributors need approval before GitHub Actions runs.
- Workflows can only use actions pinned to a commit hash (write `uses: owner/action@<hash> # v1.2.3`; Dependabot opens pull requests to update them, see `.github/dependabot.yml`).
- Secret scanning, with pushes that contain a secret rejected.
- Dependabot vulnerability alerts and fix pull requests, and private vulnerability reporting (`SECURITY.md`). Vulnerability fixes arrive right away, one per pull request; other updates arrive once a month (patch and minor grouped into one, each major separately).

The rules live in `.github/rulesets/`; run the script again after changing them.

## Tests

### Self test

```powershell
dotnet run --project tests\Edamichi.SelfTest
```

Covers hunk staging, Japanese text and Shift-JIS, branches, stashes, divergence analysis, the merge / rebase / pull / undo previews, the uncommitted-changes check before a pull (whether the pull would stop, and pulling after a stash / commit), GitHub integration (fake API) and more. CI runs it on every push and pull request.

### Screenshot mode

With `--screenshot`, the app starts off-screen without taking focus, saves the window as a PNG and exits. In test mode the real gh is never called.

```powershell
$E = ".\src\Edamichi\bin\Debug\net10.0-windows\Edamichi.exe"
& $E --screenshot out.png <repo>
& $E --screenshot out.png --view changes <repo>                     # local changes
& $E --screenshot out.png --view changes --path-mode tree <repo>    # changed files as a tree (full = paths from the root)
& $E --screenshot out.png --layout b <repo>                         # three-column layout
& $E --screenshot out.png --layout a --toggle-layout <repo>         # toggle the layout after start-up
& $E --screenshot out.png --theme light <repo>                      # light theme
& $E --screenshot out.png --switch-theme <repo>                     # switch theme after start-up (recreates the window)
& $E --screenshot out.png --terms ja <repo>                         # Git terms in Japanese
& $E --screenshot out.png --lang en <repo>                          # English UI (tests default to Japanese)
& $E --screenshot out.png --new-tab <repo>                          # new tab (start page)
& $E --screenshot out.png --auto-fetch <repo>                       # run an auto fetch first
& $E --screenshot out.png --view changes --diff-side --select-lines 2 <repo>  # side-by-side diff with selected lines
& $E --screenshot out.png --quick login <repo>                      # quick launch open
& $E --screenshot out.png --search Hanako <repo>                    # text in the commit search box
& $E --screenshot out.png --sidebar-collapsed <repo>                # collapsed sidebar
& $E --screenshot out.png --try-push <repo>                         # try a push and show the error
& $E --screenshot out.png --try-merge <branch> <repo>               # try a merge and show the conflict screen
& $E --screenshot out.png --tab-group "Work:blue:0,1" --tab-group "Research:orange:2:collapsed" <repo1> <repo2> <repo3>  # tab groups
& $E --screenshot out.png --pin main --pin remote:origin/main <repo>  # pinned branches
& $E --screenshot out.png --repo-folder <folder>                   # repository folders on the new tab (repeatable; without a repository it starts on the new tab)
& $E --screenshot out.png --view files --browse-file src/App.cs <repo>  # file browser with a file selected
& $E --screenshot out.png --prefer-preview --commit-file docs/guide.md <repo>  # select a changed file of the commit and show its preview
& $E --screenshot out.png --hide-quick-bar <repo>                  # hide the quick launch box in the title bar
& $E --screenshot out.png --recent <repo> --repo-folder <folder>     # recent repositories (repeatable)
```

`--dialog` renders just the content of a dialog (without showing it).

```powershell
& $E --screenshot out.png --dialog settings --settings-page 1 <repo>  # settings (pages start at 0)
& $E --screenshot out.png --dialog pathmenu --path-mode tree <repo>   # menu for how changed files are listed
& $E --screenshot out.png --dialog pathmenu --highlight-item 0 --theme light <repo>  # with item n highlighted (mouse over)
& $E --screenshot out.png --dialog branchmenu:main <repo>           # right-click menu of a sidebar branch (with icons)
& $E --screenshot out.png --dialog merge:<branch> <repo>              # merge / rebase (also rebase:<branch>)
& $E --screenshot out.png --dialog deliver:main <repo>                # "put the current branch into main"
& $E --screenshot out.png --animate --dialog merge:main <repo>        # capture the preview mid-animation
& $E --screenshot "f-{0:000}.png" --frames 1 --dialog rebase:origin/main <repo>  # preview as numbered frames (for GIFs)
& $E --screenshot out.png --dialog pull <repo>                        # pull (with the choices for what to do first when uncommitted changes would stop it)
& $E --screenshot out.png --dialog push <repo>                        # push
& $E --screenshot out.png --dialog undo:5 <repo>                      # undo a commit (5 = 6th in the list; add :revert to preselect revert)
& $E --screenshot out.png --dialog diverge <repo>                     # divergence helper (--run-dialog runs the recommendation)
& $E --screenshot out.png --dialog checkout:<branch> <repo>           # local-changes prompt (--run-dialog stashes and switches)
& $E --screenshot out.png --dialog setup <repo>                       # missing tools guide
& $E --screenshot out.png --dialog remotes <repo>                     # remote management
& $E --screenshot out.png --dialog init <non-git folder>              # git init (--run-dialog runs it)
```

### GitHub integration with a fake API

Instead of the real GitHub you can use a fake API serving a fictional repository, sample-org/sample-app.

```powershell
dotnet run --project tests\Edamichi.SelfTest -- --serve-mock 18765     # start the fake GitHub API (Ctrl+C to stop)
& $E --github-api http://localhost:18765 --github-repo sample-org/sample-app <repo>
& $E --screenshot out.png --github-api http://localhost:18765 --github-repo sample-org/sample-app --github-view pulls:12 <repo>
```

| Argument | What it shows |
|---|---|
| `--github-view history` | History with PR badges |
| `--github-view pulls:12` / `pulls:12:checks` / `pulls:12:files` / `pulls:12:scroll330` | PR details, checks, changed files, body scrolled by 330px |
| `--github-view pulls:12:switch` / `pulls:12:refresh` / `pulls:12:pending` | Switch to issues with a PR open / F5 on changed files / one queued line comment |
| `--github-view issues:10` / `issues::listend` / `issues::search=…` / `issues:10:author=hanako` | Issue details, end of list, search, search by author |
| `--github-view history::tools` | Toolbar status indicators |
| `--github-mine review\|author\|assignee` | "My work" filters |
| `--github-sort created-asc\|number-desc …` | List order |
| `--dialog newpr` / `newissue` / `newissue --issue-template 0` | Create a PR / issue, template chooser, template form |
| `--dialog prmerge:12` / `review:12` | Merge a PR / submit a review (`--run-dialog` to execute) |
| `--dialog remote` | Remote setup (gh is faked in tests; the real GitHub is never touched) |
| `--dialog accounts` / `accountmenu` / `defaultmenu` / `login` | Account management, menus, browser sign-in (fake gh) |
| `--repo-account you-work` / `--default-account you-dev` | Per-repository / default account |
| `--dialog notifications` (`notifications:mention`, …) / `notifbanner` / `opennotif` | Notification center, new-notification banner, opened notification |
| `--dialog commitauthor` / `commitas:you-work` / `identity:you-work` | Commit author menu, another account for one commit, edit name and email |
| `--dialog webmenu` | Choose which remote to open in the browser |

PR badges appear on local branches whose name matches the PR branch (e.g. feature/login-validation). In tests, unsent review comments are stored in `%TEMP%\Edamichi-test`.

## When no macOS runner is assigned

When GitHub's macOS runners are busy, the macOS job can fail after waiting 15 minutes without ever starting (`The job was not acquired by Runner …`). Only in that case, `.github/workflows/retry-macos.yml` reruns the job automatically (up to 3 times, for CI and releases). Build and test failures are not retried.

## UI checks in CI (regression checks)

When a pull request changes files that affect the UI (`src/`, `tests/`, `tools/`, `docs/release-notes/`, the solution, or this workflow), `.github/workflows/ui.yml` runs on GitHub's Windows runners. It doesn't run on merges to main (the PR already checked them). You can also run it by hand from the Actions page.

- **screenshots** — `tools/ci/screenshots.ps1` takes screenshots of the main screens and dialogs in Japanese / English and dark / light (using the sample repository and the fake GitHub API). It fails on a timeout, a missing image, errors in `error.log`, or text without an English translation. The images are kept in the `screenshots-1` to `screenshots-4` artifacts, so you can download them from the Actions page and check how things look
  - To be fast, the scenes are split across four jobs (two Japanese, two English; `-Shard` / `-Shards`), and each job takes 4 at a time (`-Lanes`; each lane gets its own copy of the sample repositories and settings folder). `-Only` takes just the named scenes
- **release-notes-preview** — builds the unreleased release notes with the new screenshots ([docs/release-notes/README.md](release-notes/README.md))
- **ui-tests** — `tests/Edamichi.UiTests` (FlaUI) starts Edamichi for real and drives it with the mouse and keyboard: loading the previews in the pull / integrate dialogs, selecting several tabs (Ctrl / Shift + click), closing them together, grouping, renaming and more. Screenshots of failures are kept in the `ui-test-failures` artifact

To run them locally:

```powershell
dotnet build Edamichi.sln -c Release
# Several windows open at once while it runs, so don't touch the PC (-Lanes 1 takes one at a time)
.\tools\ci\screenshots.ps1 -Bin src\Edamichi\bin\Release\net10.0-windows -TestBin tests\Edamichi.SelfTest\bin\Release\net10.0-windows -Out artifacts\screenshots
# The UI tests really use the mouse and keyboard, so don't touch the PC while they run
dotnet tests\Edamichi.UiTests\bin\Release\net10.0-windows\Edamichi.UiTests.dll --exe src\Edamichi\bin\Release\net10.0-windows\Edamichi.exe
```

Hooks in the app for UI tests: `--ui-test` (test mode, but with the window on screen), the environment variable `EDAMICHI_SETTINGS_DIR` (where settings and error.log are saved), and AutomationIds on the dialog OK / Cancel buttons (`OkButton` / `CancelButton`). Elements with an `x:Name` in XAML can be found by that name.

## Recreating the README screenshots

```powershell
.\tools\make-sample-repo.ps1 -Path $env:TEMP\sample-app
dotnet run --project tests\Edamichi.SelfTest -- --serve-mock 18765     # in another terminal
$G = "--github-api", "http://localhost:18765", "--github-repo", "sample-org/sample-app"
& $E --screenshot docs\screenshots\history.png @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\history-light.png --theme light @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\changes.png --view changes --path-mode tree @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\pull-request.png --github-view pulls:12 @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\quick-launch.png --quick login @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\undo.png --dialog undo:5 $env:TEMP\sample-app
& $E --screenshot docs\screenshots\file-modes.png --dialog pathmenu --path-mode tree $env:TEMP\sample-app
& $E --screenshot docs\screenshots\files.png --view files --browse-file src/Views/LoginForm.cs $env:TEMP\sample-app
& $E --screenshot docs\screenshots\repo-folders.png --repo-folder $env:TEMP\Repos   # a folder with a few git-init'ed folders inside
```

All repositories, people and dates in the screenshots are fictional.

The screenshots for the English README (`README.en.md`) are in `docs/screenshots/en/` and are taken with the English UI and English sample data.

```powershell
.\tools\make-sample-repo.ps1 -Path $env:TEMP\en\sample-app -English
dotnet run --project tests\Edamichi.SelfTest -- --serve-mock 18766 --english   # in another terminal
$G = "--lang", "en", "--github-api", "http://localhost:18766", "--github-repo", "sample-org/sample-app"
& $E --screenshot docs\screenshots\en\history.png @G $env:TEMP\en\sample-app
# The others use the same arguments as above plus @G, saved to docs\screenshots\en\ (pull.png uses a copy with one local commit added on main; the GIFs are made from --frames 1 image sequences)
```

## Icon

`tools/icon/make-icon.py` generates the app icon (multi-size .ico and .png).

```powershell
python tools\icon\make-icon.py src\Edamichi\Assets\Edamichi
```

## Where data is stored

| Location | Contents |
|---|---|
| `<settings folder>/settings.json` | Open tabs, recent repositories, repository folders (and the repositories found last time), window position, display options |
| `<settings folder>/pending-reviews.json` | Unsent review comments |
| `<settings folder>/error.log` | Unexpected errors |
| `%LOCALAPPDATA%\Edamichi\WebView2` | WebView2 working folder (Windows version only) |
| `avatars` (`%LOCALAPPDATA%\Edamichi\avatars` on Windows) | Avatar cache, in `Edamichi` under .NET's `LocalApplicationData` |

The settings folder is `%APPDATA%\Edamichi` on Windows, `~/Library/Application Support/Edamichi` on a Mac and `~/.config/Edamichi` on Linux.

If the settings folder of the app's former name, Sprig (`%APPDATA%\Sprig` on Windows), exists and the Edamichi one does not, its contents are copied over at start-up.

## UI language (Japanese / English)

UI text is written in Japanese and wrapped in `L("…")` / `L($"…{x}…")` (`src/Edamichi/Loc.cs`, linked into Edamichi.Core). In the English UI it is replaced with the translation from the .NET resource `src/Edamichi/Localization/Strings.en.resx` (name = the Japanese text, value = English; linked into Edamichi.Core and built into the satellite assembly `en/Edamichi.Core.resources.dll`); text without a translation stays in Japanese.

- For interpolated strings, the key is the text with the holes turned into `{0}` `{1}` … (e.g. `L($"{n} 件のコミット")` → key `"{0} 件のコミット"`). The translation uses the same numbers to fill in the values (the order may change)
- In XAML, use `Text="{l:T '日本語'}"`. When the same Japanese text needs different English in different places, use `{l:T ブランチ, En='Branches'}` / `Pick("ブランチ", "Branches")`
- The language is decided at startup (on first launch: Japanese if the OS is set to Japanese, English otherwise; change it in Settings → Appearance → Language, which takes effect after a restart on Windows and immediately on Linux and Mac)
- When you add or change text, add the translation to `Strings.en.resx` too (you can edit it with the resx editor in Visual Studio, for example). The self test section "英語の画面 (訳)" finds text without a translation and mismatched `{0}` placeholders
- To list the text that had no translation in the running app, start it with the environment variable `EDAMICHI_LOC_MISSING` set to a file name; the list is written on exit

## Linux version (experimental)

`src/Edamichi.Linux` is a Linux version whose UI is rebuilt with [Avalonia](https://avaloniaui.net/). Git operations, graph lane assignment and the merge / rebase preview calculation come from `Edamichi.Core`, shared with the Windows version; the Linux project contains only the UI. Most Core sources stay in `src/Edamichi` and are linked into the Core project. See the Japanese guide ([DEVELOPMENT.md](DEVELOPMENT.md), "Linux 版") for the full list of features and limitations.

```bash
dotnet build src/Edamichi.Linux -c Release
dotnet run --project src/Edamichi.Linux -c Release -- <repository folder>
# screenshot without a display (same options as the Windows version: --view changes, --dialog merge:main, --run-dialog, --lang en …)
xvfb-run -a dotnet src/Edamichi.Linux/bin/Release/net10.0/Edamichi.Linux.dll --screenshot out.png <repo>
```

It also covers worktrees, submodules, divergence resolution, amend, side-by-side diffs, the file view, the .gitignore editor, remote management, and GitHub pull requests, issues, notifications and accounts. Main limitations: images in pull request / issue bodies are shown as links, there is no three-column layout, no collapsing, folder grouping or filtering in the sidebar, no way to open a terminal, file changes are not watched (the repository is reloaded when you return to the window), and the file view shows Markdown, HTML and SVG as text.

UI tests (`tests/Edamichi.Linux.Tests`, Avalonia.Headless) drive the window against real git repositories and run on Linux and macOS in CI:

```bash
dotnet run --project tests/Edamichi.Linux.Tests -c Release -- artifacts/ui   # the screenshot folder is optional; --part 1/3 runs a third of the tests
```

## macOS version (experimental, Apple Silicon)

`src/Edamichi.Linux` also runs on Macs with Apple Silicon (macOS 12 or later), with the same features and limitations as the Linux version. Code used only on macOS is in `MacIntegration.cs`: the menu bar (⌘T, ⌘O, ⌘W, ⌘,, ⌘1 to ⌘5, ⌘R, ⇧⌘F / L / P), opening folders dropped on the Dock icon, and adding the Homebrew folders to PATH when started from Finder. Settings are stored in `~/Library/Application Support/Edamichi/settings.json`.

You need the .NET 10 SDK (arm64) and git (`xcode-select --install` or `brew install git`).

```bash
dotnet run --project src/Edamichi.Linux -c Release -- <repository folder>
bash tools/pack-mac.sh   # creates Edamichi.app and a zip in artifacts/mac (.NET runtime included)
```

The macos job in CI builds the app with the same script and takes screenshots and tests an update (artifacts `macos-app` and `macos-screenshots`).

The app is signed ad hoc and not notarized by Apple, so macOS blocks a downloaded copy the first time. Allow it in System Settings → Privacy & Security → Open Anyway (an app you built yourself opens normally).

## Environment variables

| Name | Meaning |
|---|---|
| `EDAMICHI_GITHUB_TOKEN` | Pass a GitHub token directly (takes precedence over gh and Git Credential Manager). Used only for github.com and the host set in the `GH_HOST` environment variable. For pull requests / issues, the gh variables `GH_TOKEN`, `GITHUB_TOKEN`, `GH_ENTERPRISE_TOKEN` and `GITHUB_ENTERPRISE_TOKEN` are used only for the same hosts |
| `EDAMICHI_TEST=1` | Test mode (never calls the real gh) |
| `EDAMICHI_SETTINGS_DIR` | Where settings and error.log are saved (for tests; keeps your real settings untouched) |
| `EDAMICHI_LOC_MISSING` | On exit, write the text that had no English translation to this file |
