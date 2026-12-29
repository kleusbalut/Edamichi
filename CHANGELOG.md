# Changelog

## [0.14.2](https://github.com/kleusbalut/Edamichi/compare/v0.14.1...v0.14.2) (2026-12-29)


### 不具合修正

* セキュリティに関わる 4 つの不具合を直す ([#130](https://github.com/kleusbalut/Edamichi/issues/130)) ([a729041](https://github.com/kleusbalut/Edamichi/commit/a72904172d028ebe2a58851249969f5555fd91d0))

## [0.14.1](https://github.com/kleusbalut/Edamichi/compare/v0.14.0...v0.14.1) (2026-12-28)


### 不具合修正

* スタッシュしてプルするとき、確定した直後から操作中にする ([#119](https://github.com/kleusbalut/Edamichi/issues/119)) ([856bc01](https://github.com/kleusbalut/Edamichi/commit/856bc014c053fed98c3463e84b8fd2f01e371971))
* ハンク・行単位のステージや破棄が、選んでいない場所に適用されることがある ([#124](https://github.com/kleusbalut/Edamichi/issues/124)) ([d6de107](https://github.com/kleusbalut/Edamichi/commit/d6de10714e4857d0a7324c57bf3d791a43ff53ae))
* フォークの PR をもう一度チェックアウトすると、手元のコミットが外れる ([#126](https://github.com/kleusbalut/Edamichi/issues/126)) ([efcdff4](https://github.com/kleusbalut/Edamichi/commit/efcdff44a8ff77512913901f184353f30e859116))
* 分岐の解決と「元に戻す」で、コミットしていない変更が消えることがある ([#125](https://github.com/kleusbalut/Edamichi/issues/125)) ([f6e3f2f](https://github.com/kleusbalut/Edamichi/commit/f6e3f2f440905a91b12cf5d509da7984106eded0))
* 日時がおかしいコミットがあると、アプリが落ちる ([#128](https://github.com/kleusbalut/Edamichi/issues/128)) ([6bd574c](https://github.com/kleusbalut/Edamichi/commit/6bd574c4b1034b4e5f6ad185b42d2bbe965f1a10))
* 選んだものと違うスタッシュを適用・削除することがある ([#127](https://github.com/kleusbalut/Edamichi/issues/127)) ([6efa49a](https://github.com/kleusbalut/Edamichi/commit/6efa49aea97c3e7f7b62a4664cac08d81650c2ee))


### 改善

* 使用中のファイルのエラーを OS によらない文にする ([#122](https://github.com/kleusbalut/Edamichi/issues/122)) ([8501dc5](https://github.com/kleusbalut/Edamichi/commit/8501dc5935b27287f8935dbcf20b7266f1d25a8a))


### 依存の更新

* .NET 10 に移行する ([#117](https://github.com/kleusbalut/Edamichi/issues/117)) ([cfafaeb](https://github.com/kleusbalut/Edamichi/commit/cfafaebc069dd91bc3f61f0418ecfa6d4a219cd6))


### ドキュメント

* 説明を Mac・Linux にも合わせる ([#120](https://github.com/kleusbalut/Edamichi/issues/120)) ([fc15bb9](https://github.com/kleusbalut/Edamichi/commit/fc15bb95960a78ddbc2a6e006ec0da5b83b06caf))

## [0.14.0](https://github.com/kleusbalut/Edamichi/compare/v0.13.0...v0.14.0) (2026-12-26)


### 新機能

* Apple Silicon の Mac で動くようにする (試験的) ([#109](https://github.com/kleusbalut/Edamichi/issues/109)) ([db2a3b7](https://github.com/kleusbalut/Edamichi/commit/db2a3b7214c636cac61af7d10d026f9044a3f397))
* Linux 版と Mac 版を配布し、アプリの中から更新できるようにする ([#115](https://github.com/kleusbalut/Edamichi/issues/115)) ([699e3d8](https://github.com/kleusbalut/Edamichi/commit/699e3d85f85a1b0af10e160fbe28f55991bae1a1))
* Linux・Mac 版に GitHub 連携を追加する ([#114](https://github.com/kleusbalut/Edamichi/issues/114)) ([3887e65](https://github.com/kleusbalut/Edamichi/commit/3887e65ade68df606983fc155140cd623a2e347b))
* Linux・Mac 版にクイック起動とリポジトリのフォルダを追加する ([#112](https://github.com/kleusbalut/Edamichi/issues/112)) ([b4ccb22](https://github.com/kleusbalut/Edamichi/commit/b4ccb226093ebdb3d89751cb472dca5cc403bd31))
* Linux・Mac 版にタブと設定画面を追加する ([#111](https://github.com/kleusbalut/Edamichi/issues/111)) ([fe3e0f0](https://github.com/kleusbalut/Edamichi/commit/fe3e0f005a84654a62d4714654c723371d2ca7d3))
* Linux・Mac 版に日常の git 操作を移植する ([#110](https://github.com/kleusbalut/Edamichi/issues/110)) ([47efb2e](https://github.com/kleusbalut/Edamichi/commit/47efb2e9f1cb36ba1231682a6861c4878d29ec11))
* Linux・Mac 版の git の機能を Windows 版にそろえる ([#113](https://github.com/kleusbalut/Edamichi/issues/113)) ([565d0bf](https://github.com/kleusbalut/Edamichi/commit/565d0bf1d4729732fab308c3df7d93d90d1582fe))
* WSL上のパスをリポジトリとして開けるようにする ([#107](https://github.com/kleusbalut/Edamichi/issues/107)) ([ed7ff55](https://github.com/kleusbalut/Edamichi/commit/ed7ff556ebca498c5b04731827a39414c39e8ee3))


### 不具合修正

* タブが消える・更新が止まるなどの不具合を直す ([#116](https://github.com/kleusbalut/Edamichi/issues/116)) ([bfe7cc0](https://github.com/kleusbalut/Edamichi/commit/bfe7cc0e4bcbb6858076bd06665f80ecfca47d7d))

## [0.13.0](https://github.com/kleusbalut/Edamichi/compare/v0.12.0...v0.13.0) (2026-12-22)


### 新機能

* フォークの同期 (Sync fork) ([#98](https://github.com/kleusbalut/Edamichi/issues/98)) ([94422dd](https://github.com/kleusbalut/Edamichi/commit/94422dd04c5bd4f3e83a3ed2d0c4c77159d434ab))


### 依存の更新

* Bump the nuget group with 5 updates ([#104](https://github.com/kleusbalut/Edamichi/issues/104)) ([6eb9ff9](https://github.com/kleusbalut/Edamichi/commit/6eb9ff994dafffa134d80e6fc3cf909de42e8823))
* Bump YamlDotNet from 18.1.0 to 18.1.2 ([0135d61](https://github.com/kleusbalut/Edamichi/commit/0135d611a02a2f1bed2c192a28112fe5b80718d2))

## [0.12.0](https://github.com/kleusbalut/Edamichi/compare/v0.11.1...v0.12.0) (2026-12-15)


### 新機能

* タブとタブグループのピン留め ([#96](https://github.com/kleusbalut/Edamichi/issues/96)) ([7b1b813](https://github.com/kleusbalut/Edamichi/commit/7b1b81316706371b2f93a0c9a098696ba14cd34e))


### 不具合修正

* 変更やスタッシュを失うことがある 4 つの不具合を直す ([#97](https://github.com/kleusbalut/Edamichi/issues/97)) ([8f27556](https://github.com/kleusbalut/Edamichi/commit/8f275565df18493b742d9a4b452218e5e2c1d3a0))


### 改善

* タブバーの ‹ › を、端までスクロールしているときは押せないように ([#94](https://github.com/kleusbalut/Edamichi/issues/94)) ([a4070e7](https://github.com/kleusbalut/Edamichi/commit/a4070e708b0a2641cee35ccbd0334a15db9c5f86))

## [0.11.1](https://github.com/kleusbalut/Edamichi/compare/v0.11.0...v0.11.1) (2026-12-12)


### 改善

* タブが多いときは縮めて、収まらなければスクロール (「+」は右端に出したまま) ([#92](https://github.com/kleusbalut/Edamichi/issues/92)) ([7081f88](https://github.com/kleusbalut/Edamichi/commit/7081f88a18fd48077fc3a8ef84d7599ae4680ac0))

## [0.11.0](https://github.com/kleusbalut/Edamichi/compare/v0.10.5...v0.11.0) (2026-12-08)


### 新機能

* プルの取り込み元が複数あるときに、原因を説明して 1 つにするダイアログを出す ([#90](https://github.com/kleusbalut/Edamichi/issues/90)) ([c61aee4](https://github.com/kleusbalut/Edamichi/commit/c61aee449a0e0ce7b2182f7b788696c006b47ca5))

## [0.10.5](https://github.com/kleusbalut/Edamichi/compare/v0.10.4...v0.10.5) (2026-12-07)


### 不具合修正

* 文字列の比較・数値や日付の変換を OS の地域の設定に左右されないようにする ([#89](https://github.com/kleusbalut/Edamichi/issues/89)) ([f70d266](https://github.com/kleusbalut/Edamichi/commit/f70d26635202a2a28926a9ddaef9497119598990))
* 新しい版の確認が 403 rate limit exceeded で失敗することがある ([#86](https://github.com/kleusbalut/Edamichi/issues/86)) ([8d6c484](https://github.com/kleusbalut/Edamichi/commit/8d6c48436548ef658d92786300aab394f6846540))

## [0.10.4](https://github.com/kleusbalut/Edamichi/compare/v0.10.3...v0.10.4) (2026-12-05)


### 不具合修正

* タブを切り替えたときに数秒固まる ([#83](https://github.com/kleusbalut/Edamichi/issues/83)) ([f7176e7](https://github.com/kleusbalut/Edamichi/commit/f7176e76975822ebc2c6ed7662d3649ebd98e933))

## [0.10.3](https://github.com/kleusbalut/Edamichi/compare/v0.10.2...v0.10.3) (2026-12-05)


### 不具合修正

* タブを切り替えたときに重くなることがある ([#81](https://github.com/kleusbalut/Edamichi/issues/81)) ([941598d](https://github.com/kleusbalut/Edamichi/commit/941598d5aeb5d2d0b6550747a8e16023b6fc98af))

## [0.10.2](https://github.com/kleusbalut/Edamichi/compare/v0.10.1...v0.10.2) (2026-12-05)


### 不具合修正

* 更新で Issue / PR の読み直しが抜ける、タブを切り替えてもフェッチされないことがある ([#80](https://github.com/kleusbalut/Edamichi/issues/80)) ([d95bef0](https://github.com/kleusbalut/Edamichi/commit/d95bef02dc942584adf266b7016533b6da722f91))


### 改善

* GitHub のリンクを右クリックでコピー・ブラウザで開く、並び順を絞り込みの横に、プッシュ / プルの数を目立たせる ([#78](https://github.com/kleusbalut/Edamichi/issues/78)) ([4cb5146](https://github.com/kleusbalut/Edamichi/commit/4cb5146479c9267c66eebf01d1ba848edd071b61))

## [0.10.1](https://github.com/kleusbalut/Edamichi/compare/v0.10.0...v0.10.1) (2026-12-03)


### 改善

* 差分・ファイルの表示でドラッグして文字列を選びコピー、.gitignore の複数行の見出しを複数行で編集 ([#72](https://github.com/kleusbalut/Edamichi/issues/72)) ([f8bd966](https://github.com/kleusbalut/Edamichi/commit/f8bd9669386e49029e3665a6bcfb09dcb9b4faf2))

## [0.10.0](https://github.com/kleusbalut/Edamichi/compare/v0.9.0...v0.10.0) (2026-12-02)


### 新機能

* プッシュが容量の上限で拒否されたら、どのファイルかを示してどうするかを聞く ([#56](https://github.com/kleusbalut/Edamichi/issues/56)) ([31371d0](https://github.com/kleusbalut/Edamichi/commit/31371d0264b429d36d9cb2bb35983ce5d3cb41f7))
* プルリクエストのマージ時に、ブランチをチェックアウト中のワークツリーも一緒に削除する ([#70](https://github.com/kleusbalut/Edamichi/issues/70)) ([f123972](https://github.com/kleusbalut/Edamichi/commit/f1239725301c1c3f5bf8ec618b4497a53e3601e8))


### 不具合修正

* .gitignore のエディタで、ファイルを読み込む前に操作すると補完が出ない・追加したパターンが消える ([#55](https://github.com/kleusbalut/Edamichi/issues/55)) ([9f91fd0](https://github.com/kleusbalut/Edamichi/commit/9f91fd0ebb1870bd9218ad857d95dd9c1acbe2e7))
* .gitignore のエディタを閉じると、メインウィンドウがほかのアプリの後ろに隠れる ([#71](https://github.com/kleusbalut/Edamichi/issues/71)) ([7b7e5de](https://github.com/kleusbalut/Edamichi/commit/7b7e5de218d0f247a1a462168b3ee078e3ed8d23))
* protect-repo.ps1 の秘密の情報の検出の設定で 400 になる ([#66](https://github.com/kleusbalut/Edamichi/issues/66)) ([4828354](https://github.com/kleusbalut/Edamichi/commit/4828354c8b48d01ae63cd62a322293405f0ccd8e))
* スタッシュして切り替え・プルするとき、未追跡のファイルまで退避して途中で止まる ([#52](https://github.com/kleusbalut/Edamichi/issues/52)) ([c86533e](https://github.com/kleusbalut/Edamichi/commit/c86533e01bbffe95f5c8db1aa8001d75ecd304d0))

## [0.9.0](https://github.com/kleusbalut/Edamichi/compare/v0.8.0...v0.9.0) (2026-12-02)


### 新機能

* サブモジュールの中の変更を、そのリポジトリの変更として扱う ([#51](https://github.com/kleusbalut/Edamichi/issues/51)) ([ea2e61a](https://github.com/kleusbalut/Edamichi/commit/ea2e61ada72c2ec066038ac22f2a0128c66851d9))


### 不具合修正

* ポップアップからタブを切り替えると、元のタブの Issue / プルリクエストの本文が表示されなくなる ([#50](https://github.com/kleusbalut/Edamichi/issues/50)) ([eda00d7](https://github.com/kleusbalut/Edamichi/commit/eda00d7d00e8189849b22cdbdf0ee51f53b5a7a7))


### 改善

* ツールバーと絞り込みの整理、戻る / 進むを画面全体で ([804ce51](https://github.com/kleusbalut/Edamichi/commit/804ce514f13fbb6c4f6b1250796754eae36cac6e))

## [0.8.0](https://github.com/kleusbalut/Edamichi/compare/v0.7.0...v0.8.0) (2026-12-01)


### 新機能

* Issue / プルリクエストの画面を整理し、コンフリクトの導線を追加 ([#44](https://github.com/kleusbalut/Edamichi/issues/44)) ([fc3c7cc](https://github.com/kleusbalut/Edamichi/commit/fc3c7ccc714f12f76285d3a5b212f8e80e693a69))
* プルリクエストのマージ時に、手元のブランチも一緒に削除できるように ([#43](https://github.com/kleusbalut/Edamichi/issues/43)) ([4aabad6](https://github.com/kleusbalut/Edamichi/commit/4aabad6992b27070c174d288dee99d11260c3a1f))


### 不具合修正

* タブのグループの編集ポップアップと、グループのラベルの見やすさを改善 ([#46](https://github.com/kleusbalut/Edamichi/issues/46)) ([7657326](https://github.com/kleusbalut/Edamichi/commit/7657326e6f5eb3c3e1130045365b55c1287a85a7))

## [0.7.0](https://github.com/kleusbalut/Edamichi/compare/v0.6.0...v0.7.0) (2026-12-01)


### 新機能

* プルリクエスト / Issue の画面のコメント欄を、ふだんは 1 行のバーに ([#42](https://github.com/kleusbalut/Edamichi/issues/42)) ([8320894](https://github.com/kleusbalut/Edamichi/commit/8320894eb9d8b0b95c5ce6ebe3077d9230c3ce20))
* プルリクエストのマージ画面をシンプルに ([#39](https://github.com/kleusbalut/Edamichi/issues/39)) ([8db074e](https://github.com/kleusbalut/Edamichi/commit/8db074ef499336062fa34e3454c9adf9be835a06))


### 不具合修正

* プルリクエスト / Issue の状態の名前を Git 用語の設定に合わせる ([#41](https://github.com/kleusbalut/Edamichi/issues/41)) ([b63be77](https://github.com/kleusbalut/Edamichi/commit/b63be779fcd3fd59baaced9034422cee83d1c130))
* 件数の表示で GitHub の検索の上限を使い切らないように ([#37](https://github.com/kleusbalut/Edamichi/issues/37)) ([d69a7a0](https://github.com/kleusbalut/Edamichi/commit/d69a7a0d8e7fcba85bda28394932dd6cdde04a82))


### ドキュメント

* 画面づくりの決まり (デザインガイド) を追加 ([#40](https://github.com/kleusbalut/Edamichi/issues/40)) ([12b6793](https://github.com/kleusbalut/Edamichi/commit/12b6793496590861af7fc2b5320dc3cbafdedbc2))

## [0.6.0](https://github.com/kleusbalut/Edamichi/compare/v0.5.0...v0.6.0) (2026-12-01)


### 新機能

* Release Please による自動リリースと PR スクリーンショットの専用ブランチ発行を導入 ([#33](https://github.com/kleusbalut/Edamichi/issues/33)) ([d674da1](https://github.com/kleusbalut/Edamichi/commit/d674da1b393e9a6bd4c4597ecf9c17e8c7616bd9))
* プルリクエスト / Issue の画面を GitHub に近づけ、マージの結果を図で確かめられるように ([#36](https://github.com/kleusbalut/Edamichi/issues/36)) ([59fd1b6](https://github.com/kleusbalut/Edamichi/commit/59fd1b6faa138501be8352f90ae6cafaf2c28199))
