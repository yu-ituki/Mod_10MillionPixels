# Mod_10MillionPixels
10 Million Pixels のMod置き場です。  

ゲームリンク  
https://store.steampowered.com/app/4738100  

# 公開中のMod
## TenMillionPixelsLowMem
10 Million Pixels のメモリ使用量が異常に多い（4〜6GBくらい食う）ので、それを軽くするModです。  
ゲームの挙動やセーブデータはそのままに、メモリ消費をだいたい半分以下（4.3GB → 1.2〜1.7GBくらい）まで減らせます。  
詳細は[こちら](./src/README.md)に書いてます。  

## TenMillionPixelsSmartHoming
終盤にポツポツ残ったピクセルを回収しやすくするModです。  
デフォルトではゴールデンピクセル発見済み＆90%以上クリアすると自動で動き出して、空振りしたボールが残りのピクセルを追尾したり、岩盤で詰まったボールが残りピクセルの隣にワープして片付けてくれます（`F7` キーでいつでもON/OFFできます）。  
詳細は[こちら](./src/SmartHoming/README.md)に書いてます。  

# 導入方法
1. まずは [BepInEx 5 (x64)](https://github.com/BepInEx/BepInEx/releases) をダウンロードしてきてください。  
   ファイル名に `win_x64` が入っているものを選んでください（バージョンは `5.4.23.x` であれば大丈夫です）。  
2. 次に 10 Million Pixels のインストールフォルダを開きます。  
   Steamのライブラリで `10 Million Pixels` を右クリック → 「管理」 → 「ローカルファイルを閲覧」で開けます。  
3. ダウンロードした BepInEx の zip を、開いたフォルダ直下に展開してください。  
   展開すると `10 Million Pixels.exe` があるフォルダに `BepInEx` フォルダや `winhttp.dll` などが置かれるはずです。  
   （`winhttp.dll` はたまにウイルスチェッカーに引っかかるっぽいので、何かあったら気にせず除外設定してください）  
4. 一度ゲームを起動してすぐ終了すると、`BepInEx` フォルダの中に `plugins` フォルダが作られます。  
5. その後、`BepInEx/plugins` フォルダの中に、[releases](https://github.com/yu-ituki/Mod_10MillionPixels/releases) に上がっている使いたいModの zip を展開してください。  

基本的にはそれだけで動作します。  

## 元に戻す方法
`BepInEx/plugins` フォルダに入れた各Modのフォルダを消せば、そのModだけ外せます。  
BepInEx ごと消したい場合は、手順3で展開した `BepInEx` フォルダや `winhttp.dll` などを削除してください。  

# 各Modのビルド手順
## 開発環境
* Windows 10/11
* .NET SDK 7.0+ または Visual Studio 2022

## ビルド手順
※事前に前述の導入方法に記載されている BepInEx を入れておいてください。  

1. `config.bat` を編集し、自身のゲームインストールフォルダのパスを記載してください。  
2. `config.bat` を叩いてください。  
3. Visual Studio で `TenMillionPixelsLowMem.sln` を開いてビルドするか、コマンドから以下を実行してください。  
   * 省メモリMod: `dotnet build src\TenMillionPixelsLowMem.csproj -c Release`
   * ホーミングMod: `dotnet build src\SmartHoming\TenMillionPixelsSmartHoming.csproj -c Release`

ビルド後に生成される DLL を `BepInEx/plugins` フォルダにコピーすれば動きます。  

# その他
その他不明点があれば[こちら](https://x.com/ituki_yu)に質問してきてください。  

# ライセンスと免責
MITライセンスです。  
あと何も責任は取りません。  
