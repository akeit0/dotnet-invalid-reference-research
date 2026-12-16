# 同じビット列を参照と整数に入れて GC をかける

[概要](../../README.md) · [コード](Program.cs) · [GCDesc](../../gcdesc.md) · [GCInfo](../../gcinfo.md)

2026-12-16、macOS ARM64、SDK 10.0.103、.NET 10.0.3。Release、`ConcurrentGarbageCollection=false`。CoreCLR と NativeAOT は同じ C# を使う。

## 何を比較したか

`Populate` で子を作り、親配列の先頭に参照と整数を格納する。整数だけの対照では `Child` を最初から null にする。子の生成と弱参照の読み出しはそれぞれインライン化を抑止した別メソッドで行い、次の GC まで観測用の強い参照を持ち越さない。親は最後に `GC.KeepAlive` に渡す。

| 親 | 条件 | [CoreCLR FullOpts](coreclr.txt) | [NativeAOT Workstation](nativeaot.txt) | [NativeAOT Server](server.txt) |
| --- | --- | --- | --- | --- |
| small | 1 要素 | 親は同じ位置、子は移動 | 親子とも移動 | 親子とも移動 |
| large | 1 万要素、要素部分 160,000 バイト | 子だけ移動 | 子だけ移動 | 子だけ移動 |
| pinned | `GC.AllocateArray<Entry>(1, pinned: true)` | 子だけ移動 | 子だけ移動 | 子だけ移動 |
| bits-only | 1 要素、整数のみ | Gen0 後に取得不可 | Gen0 後に取得不可 | Gen0 後に取得不可 |

親は格納前と最後の位置を比較し、子は格納直後、Gen0 GC 要求後、full GC 要求後に観測した。表中の「同じ位置」は観測した両端での一致を表す。large は既定の LOH しきい値を超えるサイズ、pinned は POH 指定で、所属領域をダンプで確認したわけではない。世代番号 2 だけで領域は区別できない。[割り当てと走査の実装](../../reference-storage.md)を参照。

`PASS` は強い参照がある場合の子の生存と同一性、整数の保存、整数だけの対照での弱参照の消失、移動し得る配列への `ref` 経由の書き込み、KeepAlive ありの生存を確認したことを表す。移動の有無や KeepAlive なしの結果は条件に含めない。[Tier 0](quickjit.txt) では KeepAlive なしでも取得できた。Gen0 の要求が上位世代の収集を伴ったか、どのカードが更新されたかは計測していない。

`Snapshot` は [unsafe コードの指針](https://learn.microsoft.com/dotnet/standard/unsafe-code/best-practices)で注意されている型の再解釈を使う。これは処理系に依存する観察で、参照と整数の相互変換を保証する API ではない。採取した数値の用途は表示と比較に限る。別モードの `--desc` は非公開データを直接読み、対象を macOS ARM64 CoreCLR 10.0.3 に限定する。

## 再現する

このディレクトリで実行する。パッケージ取得元は空にしてあり、NativeAOT 用パックがキャッシュにない場合は publish に `--source https://api.nuget.org/v3/index.json` を追加する。逆アセンブルは標準出力に混ざらないよう一時ディレクトリに保存する。

```sh
dotnet build -c Release
dll=bin/Release/net10.0/ReferenceLab.dll
out=$(mktemp -d)
DOTNET_TieredCompilation=0 DOTNET_JitDisasm='Program:Local*' DOTNET_JitStdOutFile="$out/full.txt" dotnet "$dll"
DOTNET_TieredCompilation=1 DOTNET_TC_QuickJit=1 DOTNET_JitDisasm='Program:Local*' DOTNET_JitStdOutFile="$out/tier0.txt" dotnet "$dll"
dotnet "$dll" --desc

dotnet publish -c Release -r osx-arm64 -p:PublishAot=true -p:ServerGarbageCollection=false -t:Rebuild -o "$out/workstation"
"$out/workstation/ReferenceLab"
dotnet publish -c Release -r osx-arm64 -p:PublishAot=true -p:ServerGarbageCollection=true -t:Rebuild -o "$out/server"
"$out/server/ReferenceLab"
```

[GCDesc の出力](desc.txt) ／ [FullOpts の逆アセンブル](jit-arm64.txt) ／ [Tier 0 の逆アセンブル](tier0-arm64.txt)。ログには代表例を保存した。CoreCLR FullOpts と NativeAOT Workstation は追加で各 5 プロセスを実行し、すべて PASS だった。逆アセンブルは行末の空白を除いた。

## GCInfo の直接解析

[採取スクリプト](capture-gcinfo.py) は Python 3、.NET 10 SDK と [dotnet-dump](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-dump) を使用する。次の例は macOS ARM64 の検証時と同じツール版を一時ディレクトリに入れる。実験プロセスのヒープダンプには環境変数などの情報が含まれ得るため、ダンプ自体は共有しない。スクリプトは自分で起動したプロセスだけを対象にし、終了時に一時ディレクトリを削除する。

```sh
dotnet build -c Release
tools=$(mktemp -d)
dotnet tool install dotnet-dump --version 10.0.750501 --tool-path "$tools" --source https://api.nuget.org/v3/index.json
DOTNET_DUMP="$tools/dotnet-dump" python3 capture-gcinfo.py 0
DOTNET_DUMP="$tools/dotnet-dump" python3 capture-gcinfo.py 1
```

`--pause` は生存試験の終了後に標準入力を待つ。スクリプトはそこでダンプを採取し、`name2ee ReferenceLab.dll Program.LocalLastUse` と `Program.LocalKeepAlive` の JIT コードアドレスを SOS の `gcinfo` に渡す。出力の後半には同一プロセスの JIT 逆アセンブルを付けた。[FullOpts](gcinfo-full.txt) ／ [Tier 0](gcinfo-tier0.txt) ／ [位置の読み方](../../gcinfo.md)

## card table を直接読む

[Cards.cs](Cards.cs) は macOS ARM64 CoreCLR 10.0.3 と `/usr/bin/nm` 用。非公開シンボルと内部レイアウトを使うため、別環境では実行を制限している。対象ランタイムのシンボルを取得できない場合も停止する。

```sh
dotnet build -c Release
dll=bin/Release/net10.0/ReferenceLab.dll
out=$(mktemp -d)
DOTNET_gcServer=0 DOTNET_TieredCompilation=0 DOTNET_JitDisasm='*Cards:Store *Cards:Number' DOTNET_JitStdOutFile="$out/cards.asm" dotnet "$dll" --cards
DOTNET_gcServer=1 DOTNET_TieredCompilation=0 dotnet "$dll" --cards
```

先頭の `server` が実際のモードを示す。終了コード 0 は計測中の収集なし、全箇所の初期値 00、整数と未変更箇所は 00、Gen0 のオブジェクトへの参照の代入とコピーは FF、子を null に置換後も FF という条件を満たしたことを示す。Gen2 のオブジェクトへの参照、最初から null の代入、null のコピーは比較対象として値を記録する。

[Workstation](cards-0.txt) ／ [Server](cards-1.txt) ／ [JIT 逆アセンブル](cards-arm64.txt) ／ [結果とランタイムのソース](../../write-barriers.md)

## 移動先をイベントと照合する

[Movement.cs](Movement.cs) の `--move`、`--pin`、`--pin-gap` は [MovementTrace の手順](../MovementTrace/README.md)で実行する。EventPipe の記録を別プロセスで解析し、GC 後に参照が指している位置と突き合わせる。
