# TenMillionPixelsSmartHoming
10 Million Pixels の終盤にポツポツ残ったピクセルを掃除しやすくするModです。  
本編攻略のバランスを壊さないように、デフォルトでは **ゴールデンピクセル発見済み かつ 90%以上クリア** したタイミングから自動で有効になります。  

ゲーム中に **`F7`** キーを押すことでいつでも ON/OFF を切り替えられます。  

# できること
* ピクセルに当たらず空振りしたボールが、近くの残っているピクセルへ自動で追尾するようになります
* 壊せない岩盤にぶつかり続けたボールは壁沿いに回り込みます
* それでもしばらく当たれない・岩盤に引っかかったボールは、残っているピクセルのすぐ隣へワープして片付けてくれます

# 設定ファイル
一度ゲームを起動すると `BepInEx/config/com.custom.tenmillionpixels.smarthoming.cfg` が作られます。  
メモ帳などで開いてお好みで調整できます。

* `Enabled`（デフォルト: `true`）：Mod の ON/OFF
* `ToggleKey`（デフォルト: `F7`）：ゲーム中の ON/OFF 切り替えキー（`None` で無効）
* `RequireGoldenPixel`（デフォルト: `true`）：ゴールデンピクセル発見済みを発動条件にするか
* `MinProgressPercent`（デフォルト: `90`）：自動発動するクリア率（0〜100）
* `IdleSecondsBeforeHoming`（デフォルト: `0.15`）：空振りしてから追尾を始めるまでの秒数
* `TurnRateDegPerSec`（デフォルト: `900`）：追尾時の曲がりやすさ
* `AffectDirectionalBalls`（デフォルト: `true`）：方向固定ボールも追尾させるか
* `EnableStuckWarp`（デフォルト: `true`）：詰まったボールの自動ワープを使うか
* `StuckWarpIdleSeconds`（デフォルト: `2.5`）：何秒空振りしたらワープさせるか

# アンインストール
`BepInEx/plugins/TenMillionPixelsSmartHoming` フォルダを消すだけで元に戻ります。  
