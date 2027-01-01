# ビルド / Build

[README に戻る](../README.md) · [テスト](TESTING.md)

この手順は現在のリポジトリのソースを対象とします。公開版を再現する場合は対応するタグのソースを使用してください。コマンドはすべてリポジトリのルートから実行します。

## 開発ビルド

Windows 上に Visual Studio 2022（.NET デスクトップ開発）、.NET Framework 4.8 Developer Pack、Windows 10/11 SDK、NuGet CLI、.NET SDK を用意します。CI では .NET SDK 10 を使用しています。

`Kiritori.sln` を開き、NuGet パッケージを復元して Kiritori プロジェクトを `Release | x64` でビルドします。コマンドラインでは次のように実行します。

```powershell
nuget restore Kiritori.sln
msbuild Kiritori\Kiritori.csproj /t:Build /m /p:Configuration=Release /p:Platform=x64 /p:SignManifests=false
```

MSIX の作成方法は [Package Build ワークフロー](../.github/workflows/package.yml) を参照してください。

## 配布用パッケージ

[release.bat](../release.bat) は ZIP / Store 用のビルドスクリプトです。[Package Build ワークフロー](../.github/workflows/package.yml) は手動実行または v タグでパッケージを生成します。配布の公開操作とは別です。現在のソースではバージョン形式は 3 要素の数値（例: `1.8.0`）です。ブランチからワークフローを手動実行する場合は、この形式の `version` を明示してください。未指定の場合は参照名をバージョンとして解釈するため、通常のブランチ名では検証に失敗します。

MSIX を作成する場合は Windows SDK と Windows Application Packaging Project のビルドツールも必要です。パッケージの生成とアプリの公開は分けて行います。
