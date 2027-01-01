# ビルド / Build

[README に戻る](../README.md) · [テスト](TESTING.md)

この手順は現在のリポジトリのソースを対象とします。公開版を再現する場合は対応するタグのソースを使用してください。コマンドはすべてリポジトリのルートから実行します。

## 開発ビルド

Windows 上に Visual Studio 2022（.NET デスクトップ開発）、.NET Framework 4.8 Developer Pack、Windows 10/11 SDK、NuGet CLI、.NET SDK を用意します。CI では .NET SDK 10 を使用しています。

`Kiritori.sln` を開き、NuGet パッケージを復元して Kiritori プロジェクトを `Release | x64` でビルドします。コマンドラインでは次のように実行します。

```powershell
msbuild Kiritori\Kiritori.csproj /t:Restore /m /p:Configuration=Release /p:Platform=x64 /p:SignManifests=false
msbuild Kiritori\Kiritori.csproj /t:Build /m /p:Configuration=Release /p:Platform=x64 /p:SignManifests=false
```

MSIX の作成方法は [Package Build ワークフロー](../.github/workflows/package.yml) を参照してください。

## 配布用パッケージ / Distribution

現在の開発ソースは日付ベースの CalVer（年2桁・月はゼロ埋めなし・日は2桁・改訂番号）を使用します。例: 2027年1月5日の改訂1は `27.105.1`、Store の数値バージョンは `27.105.1.0` です。旧版のバージョンは明示的な互換オプションでのみ扱います。

```powershell
powershell.exe -NoProfile -File tools\Build-Release.ps1 -Version 27.105.1 -CalVerFormat Compact -Target All -Verification Full -OutputDirectory D:\build\Kiritori-27.105.1
```

出力ディレクトリは未作成のものを指定します。Git のソーススナップショットを使い、Portable と Store アップロード用の成果物、ビルドマニフェスト、SHA-256 一覧を生成します。Beta は Portable のみです。MSIX の作成には Windows SDK と Visual Studio のパッケージングツールが必要です。署名・配布、Store 申請は別手順で行います。公開前に署名方針、最終バイナリのハッシュ、実機インストール・アンインストール、追加モジュール公開URL・チェックサム・実導入を確認します。Full の更新テストは稼働中の実利用アプリと同じユーザーの環境では実行せず、隔離したテスト用ユーザーまたはCIを使用してください。

[Package Build ワークフロー](../.github/workflows/package.yml) は v タグまたはバージョンを指定する手動実行でパッケージを生成しますが、リリースを公開しません。詳しい追加モジュールの作成・検証は [FFmpeg](../tools/ffmpeg-module/), [PaddleOCR](../tools/ocr-module/README.md), [GLM-OCR](../tools/glm-ocr-module/README.md) を参照してください。
