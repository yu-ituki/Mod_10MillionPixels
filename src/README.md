# TenMillionPixelsLowMem
10 Million Pixels のメモリ使用量を減らすModです。  
プレイ中のメモリ消費が 4〜6GB くらいまで膨らんで重くなりがちなので、使われていないデータや画面外の無駄なメモリ確保を省いて軽くしています。  
手元の環境ではだいたい **4.3GB → 1.2〜1.7GB** くらいまで減りました。  

ゲームの挙動やセーブデータには影響ありません。  

# 設定ファイル
一度ゲームを起動すると `BepInEx/config/com.custom.tenmillionpixels.lowmem.cfg` が作られます。  
基本的には初期設定（全部 `true`）のままで大丈夫ですが、もし環境によって不具合が出たらここで各項目を `false` にして個別に切れます。  

# アンインストール
`BepInEx/plugins/TenMillionPixelsLowMem` フォルダを消すだけで元に戻ります。  
