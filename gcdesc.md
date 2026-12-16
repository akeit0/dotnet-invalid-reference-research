# 構造体配列の GCDesc と参照位置

[概要](README.md) · [実験コード](experiments/ReferenceLab/Program.cs) · [GCDesc の実測値](experiments/ReferenceLab/desc.txt)

同じビット列を `object` と `nuint` に格納し、GC が子を移動した後の値を比較した。

```csharp
struct Entry
{
    public object? Child;
    public nuint Bits;
}
```

`Entry[]` の先頭要素に、小さな `byte[]` への参照と、その参照のビット列を整数として保存した。[macOS ARM64 の CoreCLR 10.0.3 での実測](experiments/ReferenceLab/coreclr.txt)がこちら。

| 観測した時点 | Child のビット列 | Bits | 子の世代 |
| --- | --- | --- | --- |
| 格納直後 | `0x700000F798` | `0x700000F798` | 0 |
| Gen0 GC 後 | **`0x700000F760`** | `0x700000F798` | 1 |
| full GC 後 | **`0x700000F730`** | `0x700000F798` | 2 |

子が 2 回移動し、**参照だけが 2 回書き換わった**。弱参照から取得した子と `Child` は毎回同じインスタンスだった。もう一度、今度は整数だけを残して試すと、最初の Gen0 GC の後には弱参照から子を取得できなくなった。

この違いを説明する鍵は、GC が**参照の入っている場所**を知っていることだ。ヒープ上の配列なら型に付随する情報から、実行中のメソッドなら命令位置に応じた情報から参照を見つける。参照の場所を指す言葉として、以下では「スロット」を使う。

## Entry 配列のレイアウト

macOS ARM64 の CoreCLR 10.0.3 で型情報から読み取った配置を描く。起点は配列への参照が指す場所。図ではその手前のオブジェクトヘッダーを省いた。

```text
配列からの距離      内容                    子の参照をたどる位置
 +0               MethodTable へのポインタ
 +8               配列長とパディング
+16               [0].Child                 ← ここから
+24               [0].Bits
+32               [1].Child                 ← 次は 16 バイト先
+40               [1].Bits
+48               [2].Child                 ← 繰り返す
 ...
```

配列の長さが変わっても、先頭位置と繰り返し方は同じだ。CoreCLR はこのパターンを型ごとに用意する。型の情報を持つ MethodTable の直前にある参照位置の記述が **GCDesc** だ。[gcdesc.h の定義と配置](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gcdesc.h#L22-L77)にある series は、連続する参照の集まりを表す。

## MethodTable と GCDesc の実測値

[Layout.Inspect](experiments/ReferenceLab/Program.cs) では、対象の具象型の `TypeHandle.Value` をこの版の MethodTable として読む。[先頭の flags と BaseSize](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/methodtable.h#L3889-L3895) を取り出し、[ContainsGCPointers](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/methodtable.h#L3758) が立つ型だけで [MethodTable の手前の個数と先頭の series](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gcdesc.h#L148-L188) を読む。これは非公開の配置に依存する。実験の読み取り範囲は下の 4 型に絞った。

| 型 | BaseSize | 参照を含む | series 数 | 開始位置 | 長さの情報 |
| --- | ---: | --- | ---: | ---: | --- |
| `nuint[]` | 24 | いいえ | — | — | 読まない |
| `object[]` | 24 | はい | 1 | 16 | 補正値 −24 |
| `Entry` | 32 | はい | 1 | 8 | 補正値 −24 |
| `Entry[]` | 24 | はい | −1 | 16 | 参照 1 個、スキップ 8 バイト |

series 数が正のとき、GC は補正値にオブジェクトのサイズを足して走査する長さを得る。[型を作る側で BaseSize を引き](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/methodtablebuilder.cpp#L11848-L11857)、[走査側でサイズを足す](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L27366-L27391)。

- ボックス化した `Entry` では 32 − 24 = 8 バイト。先頭の参照 1 個分になる。配列中の `Entry` はボックス化されず、実測した要素幅は 16 バイトだ。
- `object[3]` なら (24 + 3 × 8) − 24 = 24 バイト。配列長に応じて参照 3 個分になる。[配列の補正値を設定するコード](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/array.cpp#L521-L533)も確認できる。

`Entry[]` の −1 は繰り返すパターンが一つある印だ。[配列型の生成処理](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/array.cpp#L541-L603)は要素型から最初の参照位置、連続する参照の個数、次までに飛ばすバイト数を計算する。[GC のループ](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L27393-L27422)に測定値を入れると次のようになる。途中からの走査や末尾の処理は省いた。

```text
位置 = 配列先頭 + 16
各要素について
    参照を 1 個処理して 8 バイト進む
    さらに 8 バイト飛ばす
```

こうして `Bits` に子のアドレスと同じ値が入っていても、ループはその場所を飛び越す。

## 参照スロットの更新

子を生かすために参照をたどる処理と、移動先に合わせて参照を書き換える処理は別々に追える。後者では [reloc_survivor_helper](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L36582-L36604) が参照を格納している場所を [relocate_address](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/gc/gc.cpp#L36396-L36460) に渡す。引数の型は `uint8_t**` だ。古い値を `*pold_address` から取り出し、移動量を使って新しい値を計算し、同じ場所へ書き戻す。

[固定配列の実測](experiments/ReferenceLab/coreclr.txt)では、親のアドレスが変わらないまま、子の値が `…F850 → …F810 → …F7E0` と変わった。親を動かさずに、親の中の 8 バイトだけを更新できる。ここまでのソースはその仕組みを説明するもので、各関数への到達をトレースした記録は含まない。

移動量をどう決めて見つけるかは、[隣り合う配列と Brick Table の実験](compaction.md)で追う。

[関連資料 — GCInfo とローカル変数の生存期間](gcinfo.md)
