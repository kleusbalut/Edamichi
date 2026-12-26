# UI design guide

[日本語](DESIGN.md) | **English**

Rules for adding or changing screens and dialogs in Edamichi. Follow them and a new screen will look and behave like the existing ones, even if you just joined the project.

For building, testing, and taking screenshots, see [DEVELOPMENT.en.md](DEVELOPMENT.en.md). For pull request and release rules, see [RELEASING.md](RELEASING.md) (Japanese).

- [1. Principles](#1-principles)
- [2. Wording](#2-wording)
- [3. Color, type, and spacing](#3-color-type-and-spacing)
- [4. Which component to use](#4-which-component-to-use)
- [5. Common patterns](#5-common-patterns)
- [6. Checklist for a new screen](#6-checklist-for-a-new-screen)
- [7. Example: the pull request merge dialog](#7-example-the-pull-request-merge-dialog)

---

## 1. Principles

### Show only what the decision needs
- One screen or dialog asks for one decision.
- Show only what is needed to decide. Put longer explanations in tooltips or behind an (i) icon.
- Don't say the same thing twice. For example, show either "Some checks failed or are running" or "Checks: 1 failing", not both.
- When in doubt, remove. "Too cluttered" is the most common review comment.

### Choices with different outcomes use picture cards
- When the choice changes the shape of the result (merge method, display mode), lay out cards with a small picture side by side. Mark the selected card with an `Accent` border.
- Plain radio buttons are only for simple choices that a sentence can fully explain.
- Don't hide choices that aren't available. Dim them (Opacity 0.45) and say why, such as "Disabled in settings".

### Show the result before changing local history
- For operations that **change local branches or history** (merge, rebase, pull, catch up), show the result graph (`IntegratePreview`) before running them.
- For operations that **run entirely on GitHub**, such as merging a pull request, don't show a graph. The method cards and a one-line explanation are enough.

### Buttons say what happens
- Use only one primary (colored) button per screen.
- Label it with the action ("Squash and merge", "Overwrite"), not "OK" or "Yes". If the action depends on a choice, update the label when the choice changes.
- Use a red button (`danger: true`) for actions that can't be undone or that affect other people, and explain the impact in the confirmation.

### Don't ask about what is already decided
- If a repository setting already decides something, show a one-line note instead of a checkbox (for example, "The remote branch is deleted automatically (repository setting)").
- Input fields that are usually empty start as a link such as "+ Add description" and open when clicked.

### Keep commands in the background
- Don't show the git or gh command by default (`PromptDialog.ShowCommandPreview` is `false`).
- If it helps, add a quiet link on the left of the button row that shows the command on hover and copies it on click (`PromptDialog.SetFooterLeft`).

### Show status as small chips
- Show status such as mergeability, check results, and reviews as small colored chips. Put the long explanation in the chip's tooltip.
- Chips use only four color meanings (see [Colors](#colors)).

---

## 2. Wording

### How to write
- **Write the text in Japanese and wrap it in `L("…")`.** The English UI replaces it with the translation from `Strings.en.resx` (see "Screen language" in [DEVELOPMENT.en.md](DEVELOPMENT.en.md)).
- **Write Git terms in katakana and pass them through `Terms.T()`.** Commit, branch, merge, push, and so on are shown in English or katakana depending on the user's setting. In XAML use `{l:T '…'}`.
- Keep it short and polite. Use technical terms only when needed.
- Say what happens or what happened. "One commit is added to main" is clearer than "Runs the operation".
- English translations use sentence case: "Create a merge commit", not "Create A Merge Commit".

### Errors and warnings
- Say **what happened, then what to do**.
  - Example: "GitHub search rate limit reached (30 searches per minute). Please try again in about 42 seconds."
- Never show raw exception messages or API error text. Add explanations to `GitHubClient.Explain` for GitHub errors, and to `Explain` / `SuggestFixes` in `RepoView` for git errors.
- Symbols have fixed meanings: `✓` OK / `⚠` warning (you can continue) / `✗` failed or not possible.

### Adding translations
- When you add text, add its translation to `Strings.en.resx`.
- The self test's "English screen (translations)" check finds missing translations. Set `EDAMICHI_MISSING_DUMP` to a file path to get the list.

---

## 3. Color, type, and spacing

**Always use theme resource names for colors** (`FindResource("TextDim")` / `{StaticResource TextDim}`). A literal `#RRGGBB` becomes unreadable in either the dark or the light theme. The colors are defined in `src/Edamichi/Themes/Colors.Dark.xaml` and `Colors.Light.xaml`.

### Colors

| Use | Resource |
|---|---|
| Background (back to front) | `Bg0` inputs and cards / `Bg1` dialogs / `Bg2` button row and selected card / `Bg3` gray chips |
| Text | `Text` body / `TextDim` hints and labels |
| Borders and dividers | `BorderBrush` |
| Emphasis, selection, links | `Accent` (selected card border, links, (i)) / `Select` `Hover` (list selection and hover) |
| ✓ OK (green) | background `Diff.AddBg`, text `Diff.AddFg` |
| ⚠ Warning (yellow) | background `Banner.Warn`, text `St.Modified` |
| ✗ Failed (red) | background `Diff.DelBg`, text `Diff.DelFg` |
| Information only (gray) | background `Bg3`, text `TextDim` |
| GitHub screens | `Gh.Open` `Gh.Merged` `Gh.Closed` `Gh.Draft` (states), `Gh.Primary` `Gh.Btn*` (buttons) |

- Use `Gh.*` only inside the GitHub screens (pull requests and issues), so they match the colors people know from GitHub. Elsewhere use `Accent` and the other colors.
- In graphs, the base branch (main and so on) is `Accent`, and pull request or local commits are `Gh.Open` green.

### Type

| Use | Setting |
|---|---|
| Body | `UiFont`, 12.5 (dialog default) |
| Heading (first line of a dialog) | 14.5, SemiBold |
| Labels and hints | 11.5, `TextDim` |
| Smallest text | 11 (never smaller) |
| Branch names, SHAs, commands | `MonoFont` |
| Icons | `IconFont` (Segoe Fluent Icons) |

- To mix an icon and text in one `TextBlock`, split them into `Run`s and set `IconFont` only on the icon's `Run`. Setting the font on the whole `TextBlock` turns Japanese text into □.

### Spacing and corners
- Pick spacing from 4, 6, 8, 10, 12, and 14. Use about 10–14 between items and 4 between a label and its input.
- Corner radius: 8 for cards, 10 for chips (looks round). Leave inputs and buttons at their style defaults.
- A divider is a 1-pixel-high `Border` with `BorderBrush`.

---

## 4. Which component to use

### Buttons (`Themes/Controls.xaml`)

| Style | Use |
|---|---|
| `AccentButton` | Primary button (blue). The default dialog OK button |
| `GhPrimaryButton` | Primary button on GitHub screens (green: merge, create) |
| `GhButton` | Secondary button on GitHub screens (close, edit) |
| `FlatButton` | Secondary button, such as Cancel |
| `SmallButton` | Small buttons inside lists and diffs |
| `LinkButton` | Link-like actions ("Try again", "Resolve divergence…") |
| `ToolButton` | Toolbar icon buttons |
| `RoundIconButton` | Round icons (account avatar). The hover is round too |

### Choosing

| Component | Use |
|---|---|
| Picture cards | Choices with different outcomes (merge method, theme, file display) |
| `SegItem` (segmented) | 2–4 short toggles (Open / Closed, Merge / Rebase) |
| `GhTab` | Tabs on GitHub screens (underlined) |
| Radio buttons (`AddRadios`) | Simple choices a sentence can explain |
| Checkbox | Do or don't. Add an (i) for long explanations (`AddCheckBox(label, checked, info)`) |
| `ComboBox` (`AddCombo`) | Many options |

### Dialogs (`Dialogs/PromptDialog.cs`)

Build new dialogs with `PromptDialog` first.

```csharp
var d = new PromptDialog(Owner, L("ブランチを作成"), L("作成"), width: 520);
d.FitToScreen();                                   // lets long content scroll on short screens
var name = d.AddTextBox(L("ブランチ名"), "", L("例: feature/login"),
                        validate: s => s.Length == 0 ? L("ブランチ名を入力してください") : null);
var checkout = d.AddCheckBox(L("作成後にチェックアウトする"), true,
                             L("作成したブランチに手元を切り替えます"));   // with (i)
d.AddValidator(() => /* checked on OK; return an error message to keep the dialog open */ null);
if (d.ShowDialog() != true) return;
```

| Method | What it adds |
|---|---|
| `AddText(text, dim, mono)` | Text. `dim: true` uses the hint color |
| `AddTextBox(label, value, placeholder, validate, multiline)` | Input |
| `AddCheckBox(label, checked[, info])` | Checkbox, optionally with (i) |
| `AddRadios` / `AddCombo` | Choices |
| `AddElement(e)` | Your own element (cards, chips) |
| `AddGroup(() => …)` + `PromptDialog.ShowGroup(group, visible)` | Show or hide several elements together |
| `AddValidator(() => error)` | Check on OK |
| `SetFooterLeft(e)` | Left side of the button row (quiet link) |
| `OkButton` | The primary button (change its label or style) |
| `PromptDialog.Confirm(owner, title, message, okText, danger)` | Confirmation only |
| `MessageDialog.Show(owner, title, message, details)` | Message only |

### Other components

| Component | Where | Use |
|---|---|---|
| `OptionCards.Create` | `Views/OptionCards.cs` | Cards with previews in Settings |
| `MergeCard` / `StatusChip` | `Views/GitHubView.Merge.cs` | Reference for picture cards and status chips (move them to a shared place when reused) |
| `IntegratePreview` + `IntegrateScenario` | `Views/IntegratePreview.cs` and others | Result graph for operations that change local history |
| `Notify` / `NotifyWithAction` | `RepoView` | Notice after an operation (optionally with a button) |
| `ReportGitHubError` | `RepoView` | Showing GitHub API errors |

---

## 5. Common patterns

### A dialog that chooses and runs
Arrange from top to bottom:

1. **Heading**: what the operation is about (title at 14.5 SemiBold, then branches and counts in `TextDim` on one line)
2. **Status chips**: whether it can run, and any warnings
3. **Choice**: picture cards, with a one-line "what happens" below
4. **Inputs**: only what is needed. Usually-empty fields open from a "+ Add …" link
5. **Divider and after-run options**: checkboxes and notes
6. **Button row**: a quiet link on the left (if any), the primary button and Cancel on the right

### Confirmations
- Confirm only actions that can't be undone. Asking every time teaches people to click without reading.
- Say what is lost and who is affected, and label the button with the action ("Overwrite", "Log out").

### Empty, loading, and error states in lists
- Show one line in the middle of the list ("Loading…", "No … yet").
- For errors, say what happened, then what to do. If sign-in is needed, show a sign-in button right there.

### Narrow and short windows
- The CI screen is 1024×768. At that size, text must not wrap one word per line and panels must not collapse.
- Call `FitToScreen()` on dialogs with a lot of content (the button row stays visible and the body scrolls).
- Use `WrapPanel` for rows that can wrap, and set `MinHeight` on panels that must not collapse.

---

## 6. Checklist for a new screen

- [ ] Colors use resource names (no literal `#RRGGBB`)
- [ ] Readable in both dark and light themes
- [ ] Text is wrapped in `L()`, and Git terms go through `Terms.T()` / `{l:T …}`
- [ ] Translations are in `Strings.en.resx`, and the self test passes (`dotnet run --project tests/Edamichi.SelfTest -c Release`)
- [ ] Sentences read naturally with Git terms in English and in katakana
- [ ] At 1024×768, nothing collapses and text doesn't wrap oddly
- [ ] One primary button, labeled with the action
- [ ] Nothing is said twice; details are in tooltips or (i)
- [ ] A screenshot scene is added (see below)

### Adding a screenshot scene
CI screenshots every dialog on each change to catch broken layouts.

1. In `MainWindow.xaml.cs`, add a case to the screenshot handling (the `--dialog` `spec`). Call a test method that opens the dialog, and save it with `DialogTestHook` (examples: `prmerge:12`, `tagclobber`).
2. Add one line to `$scenes` in `tools/ci/screenshots.ps1`:

   ```powershell
   @{ Name = 'dlg-mydialog'; Repo = 'repo'; Args = @('--dialog', 'mydialog') }
   ```

3. Take the shots locally (one Japanese and one English):

   ```powershell
   .\tools\ci\screenshots.ps1 -Bin src\Edamichi\bin\Release\net10.0-windows -TestBin tests\Edamichi.SelfTest\bin\Release\net10.0-windows -Only 'ja-dlg-mydialog','en-dlg-mydialog'
   ```

When you open a pull request, UI checks post the screenshots in a PR comment (see "スクリーンショット" in [RELEASING.md](RELEASING.md)).

---

## 7. Example: the pull request merge dialog

This dialog was rebuilt following this guide (`Views/GitHubView.Merge.cs`).

| Before | Now | Rule |
|---|---|---|
| A long warning plus three lines about checks and reviews | Two or three small chips, details in tooltips | Show status as small chips |
| Three radio buttons with descriptions | Three picture cards and a one-line "what happens" | Choices with different outcomes use picture cards |
| A result commit graph and six result chips | Removed | No result graph for operations that run on GitHub |
| An empty "Commit description" field | Opens from "+ Add description" | Usually-empty fields start closed |
| A checkbox that couldn't be changed because deletion is automatic | A one-line note | Don't ask about what is already decided |
| A `gh pr merge …` command line | A "gh command" link at the bottom left | Keep commands in the background |
| Unavailable methods told apart only by their description | Dimmed, with "Disabled in settings" and a lock icon | Dim unavailable choices and say why |
