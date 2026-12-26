# TenMillionPixelsLowMem

『10 Million Pixels』の物理メモリ消費量（Working Set）を大幅に削減する BepInEx 5 (x64) 向けプラグインです。  
実測環境では **約 4.3 GB → 約 1.7 GB**（約 60% 削減）を確認しています。

## 何をしているか（省メモリの仕組み）

ゲームの挙動やセーブデータ形式を変更せず、以下の無駄なメモリ確保・常駐を抑制します。

1. **未使用レガシーチャンクの生成スキップ (`DisableUnusedChunks`)**
   - 現行版では描画に ComputeShader、物理に独自グリッド計算（`BallSimulator.UseGrid`）が使われており、旧来の `physicsChunks` / `visualChunks` は使用されていません。
   - にもかかわらず `6400×6400` タイル（約 1.47 GB）が両方に丸ごとコピーされ 3 重保持されていたため、これらの生成・更新をスキップします。
2. **タイトル画面での二重確保防止 (`SkipMenuWorldAlloc` / `ReuseWorldTilesArray`)**
   - スロット未選択のタイトル画面で `worldTiles`（約 1.47 GB）を確保して即終了し、スロット選択後にもう一度確保することで Mono ヒープが約 2.9 GB に倍増する問題を修正します。
   - また、シーン再読み込み時に `worldTiles` 配列を再利用して二重確保を防ぎます。
3. **到達不能な外枠エリアの生成スキップ＆物理メモリ解放 (`SkipUnreachableOuterBlocks` / `TrimOuterPagesFromWorkingSet`)**
   - `6400×6400` のうちプレイ可能領域（中央の約 1,000 万ピクセル）＋1ブロック（32タイル）マージンの外側にある完全な壁ブロックの裏生成をスキップします。
   - ワールド生成完了後、全バイトが 0 であることを検証した外枠ページに対して Windows API の `VirtualAlloc(MEM_RESET)` + `VirtualUnlock` を実行し、約 1 GB 分を物理 RAM（Working Set）から追放します。
   - さらに `ComputeTextureUpdater` の巡回リペア（`sweep`）が外枠を読み直して物理 RAM に戻さないようにスキップします。
4. **RenderTexture の最適化 (`OptimizeRenderTexture`)**
   - 2D 描画用の `6400×6400` `RenderTexture` に付いていた未使用の 16-bit 深度バッファを `depth = 0` に変更し、`OnDestroy` で確実に `Release()` します。
5. **マスク用テクスチャ読み込みの軽量化＆解放 (`OptimizeTreasureMask` / `UnloadTreasureTextureAfterMask`)**
   - `BuildTreasureMask()` の一括 `GetPixels()` を 64 行ずつのストリップ読み取りに変更し、手続きカラー有効時は未使用の `treasureRedSteps` 配列を省略します。
   - マスク構築完了後、元の `5024×5024` テクスチャ（約 72 MB）をアンロードします。
6. **起動後の GC 実行 (`RunGcAfterStartup`)**
   - マスク構築後とワールド生成完了後に `GC.Collect()` を実行し、現在のメモリ使用量を `BepInEx/LogOutput.log` に出力します。

## 設定ファイル

初回起動後に生成される `BepInEx/config/com.custom.tenmillionpixels.lowmem.cfg` から、各最適化を個別に `true` / `false` で切り替えられます（すべてデフォルト `true`）。

## アンインストール

`BepInEx/plugins/TenMillionPixelsLowMem` を削除するだけで元に戻ります（ゲーム本体ファイルやセーブデータには変更を加えません）。
