# Mod_10MillionPixels
10 Million Pixels のMod置き場です。  

ゲームリンク  
https://store.steampowered.com/app/4738100  

# 公開中のMod
## TenMillionPixelsLowMem
10 Million Pixels のメモリ使用量が異常に多い（4〜6 GB 以上になる）問題を軽減する省メモリ化Modです。  
ゲーム本体の挙動やセーブデータ形式には手を加えず、未使用レガシーデータの生成停止や到達不能な外枠エリアの物理メモリ解放などにより、**約 4.3 GB → 約 1.2〜1.7 GB**（実測）まで物理メモリ消費を削減します。  
詳細は[こちら](./src/README.md)に書いてます。  

## TenMillionPixelsSmartHoming
終盤（デフォルト：ゴールデンピクセル発見済み ＆ 90% 以上クリア）に細かく散らばった残りピクセルを掃除するためのスマート・ホーミング＋スタック時ワープModです。  
空振りしたボールが最寄りの掘削可能ピクセルへ自動で追尾し、複雑な岩盤で詰まったボールは残存ピクセルの隣へワープして片付けてくれます（`F7` でいつでも ON/OFF 可能）。  
詳細は[こちら](./src/SmartHoming/README.md)に書いてます。  

# 導入方法
まずは [BepInEx 5 (x64)](https://github.com/BepInEx/BepInEx/releases) をダウンロードしてきてください。  
バージョンは `5.4.23.x`（x64）であれば大丈夫です。（Unity 6 向けの動作実績は `5.4.23.6`）  
ダウンロードしたBepInExをゲームのインストールフォルダ直下に展開してください。  
展開すると `10 Million Pixels.exe` があるフォルダに `BepInEx` フォルダや `winhttp.dll` などが置かれるはずです。  
（`winhttp.dll` はたまにウイルスチェッカーに引っかかるっぽいので何かあったら気にせず除外設定してください）  

その後、`BepInEx/plugins` フォルダ以下に [releases](https://github.com/yu-ituki/Mod_10MillionPixels/releases) に上がっている zip を展開してください。  
基本的にはそれだけで動作します。  

# 各Modのビルド手順
## 開発環境
* Windows 10/11
* .NET SDK 7.0+ または Visual Studio 2022
* TargetFramework: `netstandard2.1`

## ビルド手順
※事前に前述の導入方法に記載されているBepInExを入れておいてください。  

1. `config.bat` を編集し、自身のゲームインストールフォルダのパスを記載してください（引数でパスを渡すこともできます）。  
2. `config.bat` を実行してください（`LocalPaths.props` が生成されます）。  
3. 以下のようにビルドしてください（Visual Studio で `TenMillionPixelsLowMem.sln` を開いてビルドすることもできます）。  
   - 省メモリ Mod: `dotnet build src\TenMillionPixelsLowMem.csproj -c Release`
   - スマート・ホーミング Mod: `dotnet build src\SmartHoming\TenMillionPixelsSmartHoming.csproj -c Release`

ビルド後に生成される各 DLL を `BepInEx/plugins/` 配下にコピーすれば動きます。  

# その他
その他不明点があれば[こちら](https://x.com/ituki_yu)に質問してきてください。  

# ライセンスと免責
MITライセンスです。  
あと何も責任は取りません。  
