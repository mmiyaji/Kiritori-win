# Kiritori v27.105.1 Release Notes / リリースノート

Release date / リリース日: 2027-01-02 (JST; planned / 公開予定)

This release retains the calendar-version identifier already used by the reviewed test build. The identifier is not a statement of the actual publication date. Microsoft Store availability may follow separately.

レビュー済みテスト版の CalVer 番号を引き継ぎます。バージョン番号は実際の公開日を示すものではありません。Microsoft Store での提供開始日は別になる場合があります。

## 日本語

### キャプチャ・編集・表示

- 切り取った画像に矩形、矢印、文字、番号マーカー、モザイクなどの注釈を追加できます。矢印スタイル、色、線幅などを選択でき、元に戻す・やり直しにも対応します。
- 画像全体にモザイク、セピア、グレースケールの効果を適用できます。保存形式は PNG / JPEG / BMP から選べます。
- 拡大・縮小や手動リサイズ時の描画、極小の範囲、マルチディスプレイの座標と拡大率の処理を見直しました。

### ライブプレビュー・録画

- Windows Graphics Capture を優先するキャプチャ方式を追加しました。対応していない環境やキャプチャ失敗時などは GDI 互換方式に切り替えます。
- ライブプレビューのフレーム制御、GIF / MP4 録画、メモリ使用量とリソース解放を改善しました。GIF の出力効率も見直しました。
- MP4 録画用の FFmpeg は設定の拡張機能から追加・管理できます。

### OCR

- キャプチャ画像をダブルクリック、右クリックメニュー、または既定の `Ctrl + Shift + T` で文字選択モードに入り、認識された文字の範囲をドラッグしてコピーできます。選択単位は OCR が認識した単語です。
- Windows OCR の改行・空白・大きな画像の処理を改善し、履歴から認識言語を選んで再認識できるようにしました。
- 任意の追加モジュールとして PaddleOCR と GLM-OCR（いずれもプレビュー）に対応しました。公開済みモジュールは設定から明示的にインストールでき、処理は端末内で行います。GLM-OCR は約1.5 GBで GPU 搭載環境を推奨します。認識結果は確認してから利用してください。

### 設定・履歴・アップデート

- 設定画面を左サイドバー形式に刷新し、ライト・ダークテーマ、日本語・英語表示、ショートカットの設定を見直しました。
- 履歴を一覧とプレビューで確認できるようにし、検索、OCR 結果、読み込みの体験を改善しました。
- スタンドアロン版では GitHub Releases の更新確認と任意の Beta 版確認に対応します。Store 版は Microsoft Store の更新サービスを利用します。
- 追加モジュールは本体とは独立して管理し、インストール・更新時に整合性を検証します。既定の Windows OCR は追加モジュールを必要としません。

## English

### Capture, editing and display

- Add rectangles, arrows, text, numbered markers and pixelation to captured images. Choose arrow styles, colors and stroke widths, with undo and redo support.
- Apply mosaic, sepia and grayscale effects to the entire image. Choose PNG, JPEG or BMP when saving.
- Improved rendering during zooming and manual resizing, handling of very small capture regions, and coordinate and scaling handling across multiple displays.

### Live preview and recording

- Added a capture mode that prefers Windows Graphics Capture, with GDI compatibility fallback when the environment or capture operation requires it.
- Improved live-preview frame control, GIF and MP4 recording, memory handling and resource cleanup. Reviewed GIF output efficiency.
- Add and manage the FFmpeg module needed for MP4 recording from Settings.

### OCR

- Enter text selection mode by double-clicking a captured image, using its context menu, or pressing the default shortcut `Ctrl + Shift + T`. Drag to select and copy recognized text. Selection granularity follows the words identified by OCR.
- Improved Windows OCR handling of line breaks, whitespace and large images. Choose the recognition language and run OCR again from capture history.
- Optional PaddleOCR and GLM-OCR modules (both previews) are supported. Published modules can be installed explicitly from Settings, and recognition runs locally. GLM-OCR is approximately 1.5 GB; a GPU-equipped system is recommended. Review recognition results before using them.

### Settings, history and updates

- Redesigned Settings with a left navigation sidebar, light and dark themes, Japanese and English UI improvements, and configurable shortcuts.
- Added a list-and-preview history layout and improved search, OCR results and loading behavior.
- The standalone edition can check GitHub Releases for updates, with optional beta checks. The Store edition uses Microsoft Store update services.
- Optional modules have independent version management and integrity checks for installation and updates. Built-in Windows OCR does not require an additional module.
