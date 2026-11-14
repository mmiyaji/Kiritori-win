# Kiritori for Windows

Kiritori は、画面の一部を切り取り、デスクトップの最前面に固定する Windows 用アプリです。切り取った画像は枠のないウィンドウとして表示されるため、別のアプリで作業しながら資料や画面の一部を参照できます。

[公式サイト](https://kiritori.ruhenheim.org/) · [Microsoft Store](https://apps.microsoft.com/detail/9pd5wck38p07) · [リリースノート](RELEASE_NOTES.md)

Kiritori captures a region of your screen and immediately keeps it on top as a borderless window. Use it to keep a reference visible while working in another app. It also supports live previews, OCR, annotations, image effects, and GIF/MP4 recording. See the [English website](https://kiritori.ruhenheim.org/?lang=en) for features and instructions.

## 動作環境とインストール

Windows 10 バージョン 1809 以降、または Windows 11（x64）に対応しています。.NET Framework 4.8 が必要です。

[Microsoft Store](https://apps.microsoft.com/detail/9pd5wck38p07) からインストールできます。起動中はタスクバーの通知領域に常駐します。

## 基本的な使い方

1. Kiritori を起動します。
2. `Ctrl + Shift + 5` を押し、切り取りたい範囲をドラッグします。
3. 切り取った画像が最前面に固定されます。参照しやすい位置へ動かし、別のアプリで作業を続けます。

画像の右クリックメニューから、拡大縮小、不透明度、コピー、保存などを操作できます。ウィンドウの右上にカーソルを置くと閉じるボタンが表示され、`Esc` でも閉じられます。

![持ち物リストの一部を切り取り、元の画面の手前に表示した例](site/assets/img/pin-doc-ja.webp)

## 機能

### 切り取りと表示

- 選択した範囲を、枠のないウィンドウで最前面に表示します。
- 拡大縮小、最前面固定、影の表示を切り替えられます。不透明度は 100・90・80・50・30% から選べます。
- ウィンドウの端をドラッグしてサイズを変更できます。`Shift` を押しながら操作すると縦横比を保ちます。
- 画像のコピー、保存、読み込み、印刷に対応しています。通知領域のアイコンの右クリックメニューから、過去に切り取った画像を履歴で開き直せます。

### ライブプレビューと録画

`Ctrl + Shift + 6` で範囲を選ぶと、その範囲の変化を別ウィンドウにリアルタイムで表示します。進捗表示や別のモニターの様子を手元で確認するときに使えます。一時停止したフレームは、通常の切り取りウィンドウに取り込めます。

- 右クリックメニューから GIF または MP4 の録画を開始できます。MP4 の書き出しには FFmpeg が必要で、設定の「拡張機能」タブから追加できます。
- モザイク、セピア、グレースケールを適用できます。モザイクは3段階で、選択した効果は静止画保存、通常の切り取りウィンドウへの取り込み、録画にも反映されます。
- 画像効果は一時停止中も切り替えられ、ウィンドウごとに保持されます。新しいウィンドウは加工なしで開始します。
- タイトルバーは初期状態では非表示です。右クリックメニューで切り替えられ、次回起動時にも設定が引き継がれます。

キャプチャ方式の `Auto` は Windows Graphics Capture による GPU キャプチャを優先します。未対応環境、初期化失敗、キャプチャエラー、複数モニターにまたがる範囲では GDI 互換方式に切り替わります。

### 文字の読み取り（OCR）

`Ctrl + Shift + 4` で範囲を選ぶと、中の文字を認識してクリップボードにコピーします。切り取り済みの画像からも、右クリックメニューで読み取れます。認識には Windows の OCR 機能を使用し、PC 内で処理します。

### 注釈と画像加工

- `Ctrl + E`、または右クリック →「編集」→「注釈を編集」から、矩形、矢印、文字、番号付きマーカー、部分モザイクを追加できます。色、線、文字サイズなどの調整と、元に戻す・やり直しに対応しています。
- 右クリック →「編集」→「画像効果」から、画像全体にモザイク、セピア、グレースケールを適用できます。モザイクは3段階で、元画像を保ったまま表示を切り替えます。コピーや保存には選択中の効果が反映されます。
- 「ペイントで編集する」を選ぶと、現在の画像を一時 PNG ファイルとしてペイントで開きます。保存してペイントを閉じると、Kiritori 側の画像も更新されます。PNG の透明部分は失われる場合があります。

## ショートカット

キャプチャ・OCR・ライブプレビューのキーは初期設定です。設定の「ショートカット」タブで変更できます。

| 操作 | キー |
|---|---|
| 範囲を切り取り、最前面に固定 | `Ctrl + Shift + 5` |
| 範囲内の文字を読み取る | `Ctrl + Shift + 4` |
| ライブプレビューを開始 | `Ctrl + Shift + 6` |
| 注釈を編集 | `Ctrl + E` |
| 画像をコピー | `Ctrl + C` |
| コピーして閉じる | `Ctrl + X` |
| 画像を保存 | `Ctrl + S` |
| 画像ファイルを読み込む | `Ctrl + O` |
| 新しく画像を開く | `Ctrl + N` |
| 印刷 | `Ctrl + P` |
| 最前面固定を切り替える | `Ctrl + A` |
| 影の表示を切り替える | `Ctrl + D` |
| 等倍で表示 | `Ctrl + 0` |
| 拡大 / 縮小 | `Ctrl + +` / `Ctrl + -` |
| 少しずつ移動 | 矢印キー |
| 大きく移動 | `Shift` + 矢印キー |
| 閉じる | `Esc` / `Ctrl + W` |
| 最小化 | `Ctrl + H` |

## 開発

### ビルド

Visual Studio 2022、Windows 10/11 SDK、NuGet CLI、.NET SDK を用意します。CI では .NET SDK 10 を使用しています。

`Kiritori.sln` を開き、NuGet パッケージを復元して `Release | x64` でビルドします。コマンドラインでは次のように実行します。

```powershell
nuget restore Kiritori.sln
msbuild Kiritori\Kiritori.csproj /t:Build /m /p:Configuration=Release /p:Platform=x64 /p:SignManifests=false
```

MSIX の作成方法は [Package Build ワークフロー](.github/workflows/package.yml) を参照してください。

### テスト

```powershell
dotnet test Kiritori.Tests\Kiritori.Tests.csproj --configuration Release
```

ライブキャプチャの加工・録画処理は、Release/x64 ビルド後に次のスクリプトで検証できます。加工の出力検証には FFmpeg が必要です。

```powershell
powershell.exe -NoProfile -STA -File tools\Test-LiveFrameEffects.ps1
powershell.exe -NoProfile -STA -File tools\Test-LiveCaptureStability.ps1 -AssemblyPath Kiritori\bin\x64\Release\Kiritori.exe
```

`Test-LiveFrameEffects.ps1` は、加工表示、GIF キュー、GIF/MP4 出力、一時停止中の加工解除を確認します。生成物は `Kiritori.Tests\TestResults\LiveFrameEffects` に保存されます。

`Test-LiveCaptureStability.ps1` は、録画処理の競合、GIF のメモリ上限、終了時のリソース解放を確認します。GIF の待機中・処理中の元画像と蓄積済み画像には、合計512 MiBの保持上限があります。画像加工やエンコードの一時領域はこの上限に含みません。

### 性能計測

```powershell
# 描画処理
dotnet run --project tools\LivePreviewPerfBenchmark\LivePreviewPerfBenchmark.csproj -c Release

# キャプチャ方式別の計測
dotnet run --project tools\LiveCaptureBackendBenchmark\LiveCaptureBackendBenchmark.csproj -c Release -- --target-fps 15
```

## 不具合の報告

不具合や改善案は [GitHub Issues](https://github.com/mmiyaji/Kiritori-win/issues) へお願いします。変更内容は [リリースノート](RELEASE_NOTES.md)、データの取り扱いは [プライバシーポリシー](https://kiritori.ruhenheim.org/privacy.html) を参照してください。
