# テスト / Testing

[README に戻る](../README.md) · [ビルド](BUILD.md)

この手順は現在のソースを対象とします。Windows で [開発ビルド](BUILD.md) の準備を行い、リポジトリのルートから実行してください。

## 単体テスト

```powershell
dotnet test Kiritori.Tests\Kiritori.Tests.csproj --configuration Release -p:Platform=x64
```

## ライブキャプチャの回帰テスト

ライブキャプチャの加工・録画処理は、Release/x64 ビルド後に次のスクリプトで検証できます。加工の出力検証には FFmpeg が必要です。

```powershell
powershell.exe -NoProfile -STA -File tools\Test-LiveFrameEffects.ps1
powershell.exe -NoProfile -STA -File tools\Test-LiveCaptureStability.ps1 -AssemblyPath Kiritori\bin\x64\Release\Kiritori.exe
```

`Test-LiveFrameEffects.ps1` は、加工表示、GIF キュー、GIF/MP4 出力、一時停止中の加工解除を確認します。生成物は `Kiritori.Tests\TestResults\LiveFrameEffects` に保存されます。

`Test-LiveCaptureStability.ps1` は、録画処理の競合、GIF のメモリ上限、終了時のリソース解放を確認します。GIF の待機中・処理中の元画像と蓄積済み画像には、合計512 MiBの保持上限があります。画像加工やエンコードの一時領域はこの上限に含みません。

## 性能計測

```powershell
# 描画処理
dotnet run --project tools\LivePreviewPerfBenchmark\LivePreviewPerfBenchmark.csproj -c Release

# キャプチャ方式別の計測
dotnet run --project tools\LiveCaptureBackendBenchmark\LiveCaptureBackendBenchmark.csproj -c Release -- --target-fps 15
```

## CI

[CI ワークフロー](../.github/workflows/ci.yml) は Windows でアプリをビルドし、単体テストと C1 分岐カバレッジ 95% 以上を確認します。設定は [c1.runsettings](../Kiritori.Tests/c1.runsettings) を参照してください。

## 追加の回帰テスト

[tools/](../tools/) に注釈、ローカライズ、ウィンドウの表示を確認するテストスクリプトと性能計測プロジェクトがあります。実画面を操作するテストは、テスト用の Windows セッションで実行してください。

Web サイトのナビゲーション状態は、Node.js で次のコマンドから確認できます。

```powershell
node scripts/test-site-navigation.mjs
```


## リリース確認

`tools/Build-Release.ps1` の `-Verification Full` は通常のビルドに加え、配布ファイル、言語、FFmpeg、ライセンス、更新・復元の関連テストを実施します。公開前にテスト専用 Windows プロファイルで以下も別途確認します。

- 旧版からの更新と更新失敗時の復元、Beta から正式版への更新。
- オプションの各モジュールの公開URLからの明示的なダウンロード、整合性検証、認識・キャンセル・更新・削除。
- Store パッケージのインストール、更新、アンインストール、既存スタンドアロン版との共存。
- 実画面のキャプチャ、文字選択、注釈、履歴、ライト／ダーク、DPI、GPU／互換方式。
