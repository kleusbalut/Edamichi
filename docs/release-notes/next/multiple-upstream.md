<!-- 種類: feat -->
<!-- 書き方は docs/release-notes/README.md -->
### プルの取り込み元が複数あるときの案内
プルが「Cannot fast-forward to multiple branches」で止まったとき、原因と直し方を案内するようにしました。これは、ブランチにプルで取り込むリモートブランチ (上流) が 2 つ以上設定されているときに起こります (ほかのツールや `git config --add` で設定を足したときなど)。
- 取り込むブランチを 1 つ選ぶダイアログを出します。ブランチと同じ名前のものをおすすめとして選んでおき、設定を直したらそのままプルし直します
- プルを押したときにも先に確かめて、同じダイアログを出します
- リベースでのプル (「Cannot rebase onto multiple branches」) や、コミットのないブランチ (「Cannot merge multiple branches into empty head」) でも同じです

![取り込み元を 1 つにするダイアログ](shot:ja-dlg-multiupstream)

<details><summary>English</summary>

### Guidance when a branch has more than one pull source
When a pull stops with "Cannot fast-forward to multiple branches", the app now explains why and how to fix it. This happens when the branch has two or more remote branches (upstreams) set to pull from, for example after another tool or `git config --add` added one.
- A dialog lets you choose the one branch to pull from. The branch with the same name is preselected as recommended, and the pull runs again after the setting is fixed
- Pressing Pull checks this first and shows the same dialog
- The same applies to pulling with rebase ("Cannot rebase onto multiple branches") and to a branch with no commits ("Cannot merge multiple branches into empty head")

![The dialog for choosing one pull source](shot:en-dlg-multiupstream)

</details>
