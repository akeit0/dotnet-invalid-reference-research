# compacting GC の移動計画と pinned plug

[概要](README.md) · [実験コード](experiments/ReferenceLab/Movement.cs) · [再現手順](experiments/MovementTrace/README.md) · [実測ログ](experiments/MovementTrace/results.txt)

macOS ARM64 の CoreCLR 10.0.3 で、隣接する配列の一つを固定し、Gen0 GC の移動計画と収集後のアドレスを照合した。

## 固定の有無による移動量の違い

`byte[1000]` を 18 個作り、`slots[0]`、`[5]`、`[6]`、`[13]` を null にした。以下の番号はすべて配列を保持する `slots` の添字だ。9 番と 10 番は独立した配列で、互いへの参照は持たない。

強制した Gen0 GC の前後で、各配列のアドレスの差を計算した。単位はバイト。負の値は低いアドレスへの移動を表す。

| 条件 | 8 番 | 9 番 | 10 番 | 11 番 | 12 番 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 固定なし | −10,760 | −10,760 | −10,760 | −10,760 | −10,760 |
| 9 番だけ固定 | −10,760 | **0** | **0** | −12,784 | −12,784 |
| 9 番だけ固定し、10 番への参照を外す | −10,760 | **0** | — | −12,784 | −12,784 |

固定には `GCHandle.Alloc(slots[9], GCHandleType.Pinned)` を使った。固定した条件で、GC 前の 9 番と 10 番の先頭は 1,024 バイト離れていた。配列のデータは 1,000 バイトで、ここでは管理情報などを含めて 1,024 バイトずつ並んでいる。

## コピー前の計画をイベントで読む

[dotnet-trace](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-trace) で EventPipe の [GCBulkMovedObjectRanges](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/ClrEtwAll.man#L3015-L3023) を採取した。各範囲の `OldRangeBase` と `NewRangeBase` は移動前後の先頭アドレス、`RangeLength` はバイト数を表す。compacting GC では移動量がゼロの範囲も含まれる。[イベントを書き出すコード](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/eventtrace_gcheap.cpp#L260-L275)は `OldRangeBase` に移動量を足して `NewRangeBase`を記録する。

[9 番を固定した実行](experiments/MovementTrace/results.txt#L54-L81)から、対象の前後を抜き出す。

| 含まれる配列 | `OldRangeBase` | `NewRangeBase` | `RangeLength` |
| --- | --- | --- | ---: |
| 8 | `0x700004E990` | `0x700004BF88` | 1,024 |
| **9、10** | **`0x700004ED90`** | **`0x700004ED90`** | **2,048** |
| 11、12 | `0x700004F590` | `0x700004C3A0` | 2,048 |

9 番と 10 番は一つの範囲に入っている。[10 番への参照を外した実行](experiments/MovementTrace/results.txt#L96-L124)では、移動量ゼロの範囲は 1,024 バイトに縮んだ。11 番はどちらでも動いた。

[compaction を行う分岐](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L34682-L34688)では `DiagWalkSurvivors`、`relocate_phase`、`compact_phase` の順に呼ぶ。[診断側のコールバック](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/gcenv.ee.cpp#L898-L921)へ、[walk_plug](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L37083-L37108) が範囲と移動量を渡す。実験では、こうして記録された計画を GC 完了後の参照と照合した。

## Mark phase と Plan phase

ここからは macOS ARM64、CoreCLR v10.0.3 の Small Object Heap（SOH）で、blocking GC が compaction を選ぶ経路を追う。[background GC との分岐](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L22727-L22746)や、[compaction の判断](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L34255-L34260)もある。毎回すべての生存オブジェクトが動くわけではない。

### Mark phase で生存する配列を見つける

[ルートの列挙](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L30294-L30316)と、[古い世代のカード走査](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L30363-L30398)が入口になる。今回、`slots` は事前の full GC をまたいで保持され、その後で若い配列を代入した。[write barrier](write-barriers.md)が記録した候補を使える場面だ。[参照をたどるコード](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L28384-L28420)では、型情報から子を列挙してマークする。

### Plan phase で連続するオブジェクトをまとめる

CoreCLR のコードには **plug** という名前が出てくる。一緒に移動させる連続したオブジェクトのまとまりだ。[plan_phase のループ](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L33633-L33689) はマーク済みのオブジェクトから始め、固定状態が同じ間、整列済みのサイズずつ先へ進む。

ここに[pinned plug の特別な処理](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L33688-L33704)がある。直後にもマーク済みのオブジェクトがあれば、その 1 個分だけ範囲を延ばす。実装コメントは、固定したオブジェクトの一部を作業用の隙間に使えないため、次の非固定オブジェクトを使うと説明している。

```text
固定なし       [ 8   9  10  11  12 ]   同じ移動量
9 を固定       [ 8 ] [ 9  10 ] [ 11  12 ]
                       pinned plug
10 を外す      [ 8 ] [ 9 ]  空  [ 11  12 ]
```

今回の 2,048 → 1,024 バイトという変化はこの分岐と一致する。**10 番を指すポインタが次回の GC でも有効という保証はない。** 物理的な隣接、マーク状態、ランタイムの実装に依存する。固定した親から参照される子が動いた[前の実験](reference-storage.md)とも両立する。今回効いたのはヒープ上で隣り合っていたことだ。

### 移動先を予約し、移動量を残す

[pinned plug は元の位置を使う](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L33899-L33912)。[動かせる範囲](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L33782-L33836)は大きさに応じて収集対象の世代内に場所を確保したり、古い世代の空きを試したりする。収集対象の世代に確保する経路では、[空きと pinned plug の境界を確認](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L20866-L20884)し、[割り当て位置](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L21010-L21038)を[サイズとパディング分進める](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L21085-L21111)。単純に手前で回収した配列の合計サイズを引けば決まるとは限らない。

決まったら [`new_address - plug_start` を記録し、木にノードを挿入](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L33942-L33970)する。[移動量の格納場所](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L30951-L30966)は plug の先頭直前で、読み出す際には下位 2 ビットを除く。

## Relocate phase で旧アドレスから移動量を探す

Brick Table は、参照先の旧アドレスから、そのアドレスを含む plug の移動量を検索するための索引だ。

1. [64 ビット版の brick は 4,096 バイト](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L8719-L8735)。旧アドレスから GC の `lowest_address` を引き、4,096 で割る。OS のページサイズとは別の単位だ。
2. [表の値](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L8746-L8766)が正なら、brick 先頭から「値 − 1」バイト先に木の根がある。負ならその値を brick 番号に足して前に戻る。0 は未割り当て。[複数の brick にまたがる plug の扱い](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L31047-L31082)もここで効く。
3. [tree_search](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L36356-L36394) が旧アドレスとノードの位置を比べる。[relocate_address](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L36420-L36459) は通常、見つけたノードの移動量を旧アドレスに足す。候補が旧アドレスより後なら、隙間のサイズを使うか、一つ前の brick に戻って探す。
4. 求めた値を `*pold_address = new_address` で参照スロットに書き戻す。[古い親のカードを再び調べる箇所](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L37420-L37448)では、今度は `relocate_address` を渡している。

### 12 番の新アドレスを手で計算する

[固定なしのログ](experiments/MovementTrace/results.txt#L12-L37)では 8〜12 番が長さ 5,120 バイトの範囲に入っていた。12 番は `OldRangeBase` からちょうど 4,096 バイト先。先頭と違う brick にあっても、同じ移動量を使う。

```text
OldRangeBase = 0x12A652998
NewRangeBase = 0x12A64FF90
12 番    0x12A653998       移動量   −10,760 バイト

範囲内の位置 = 0x12A653998 − 0x12A652998 = 0x1000
新しい参照   = 0x12A64FF90 + 0x1000     = 0x12A650F90
GC 後の実測                              0x12A650F90
```

実験の照合コードではイベントの範囲を検索した。GC 内部の Brick Table や木の中身を直接採取したわけではない。移動量が同じでも別の範囲に分かれる場合があり、実際に 7 番と 8 番はどちらも −10,760 バイトで、範囲の番号は異なった。

## Compact phase でのデータのコピー

ここまでで参照先の新しい位置は分かっている。[compact_plug](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L37676-L37701) は元の先頭に移動量を足してコピー先を求め、[gcmemcopy](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L37754-L37762) に先頭とサイズを渡す。今回の compacting GC では、参照の書き換えが先で、実データのコピーが後だ。

[照合プログラム](experiments/MovementTrace/Program.cs)では、3 条件を各 6 回、計 18 プロセスで確認した。保持した延べ **246 個**の配列すべてで計画から求めたアドレスと GC 後の値が一致し、先頭と末尾に書いた識別用の値も保たれていた。これは移動量ゼロの配列を含む。
