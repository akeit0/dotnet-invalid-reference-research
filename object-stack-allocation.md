# オブジェクトをスタックに置いたとき、GC は何を追うのか

[調査概要](README.md) · [GC の環境差](gc-environments.md) · [write barrier](write-barriers.md)

**スタック上にあるクラスのインスタンス自体は動かない。その中の `object` フィールドが指すヒープ上の子は動き得る。** この二つを分けて扱う仕組みが、.NET の Object Stack Allocation を考える出発点になる。

ここでは「スタックとヒープ」を、格納場所、値の指す先、GC への報告方法という三つの観点で調べる。GC が内部で使うマーク用の作業スタックや、IL の評価スタックとも区別する。特記のないソースは .NET 10.0.14。以下は実装と上流テストを読んだ結果で、手元でのコード生成結果ではない。

## 1. .NET のテストにある、両方を指し得る変数

最初に読むなら [TestMixOfReportingAndWriteBarriers](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/ObjectStackAllocationTests.cs#L388-L416) がよい。ローカルで作った親 `c1` と、既存のヒープ上の親 `c2` がある。条件分岐でそのどちらかを `c3`、`c4` に入れ、`GC.Collect()` の後に各親の参照フィールド `o` を書き換える。

```text
                スタック                           GC ヒープ
          ┌──────────────────┐               ┌──────────────┐
  c1 ───► │ 親 A   [ o ] ────┼─────────────► │ 子への参照先 │
          └──────────────────┘               └──────────────┘

  c2 ──────────────────────────────────────► 親 B  [ o ]
  c3 ───► 条件に応じて親 A または親 B
  c4 ───► 別の条件に応じて親 B または親 A
```

図は一般化した配置例。上流テストの `o` には文字列リテラルも使われる。リテラルの物理的な移動を立証するテストではない。

| 見ている値 | GC への報告の考え方 | その親の `o` に書くとき |
| --- | --- | --- |
| `c1` 自身 | スタック上のオブジェクトだけを指す場合、親のアドレスを GC 参照として報告する必要がない | 宛先がスタックと分かればバリアを省ける |
| `c1.o` の中身 | ヒープ上の子を指し得るので、親と独立して参照として扱う | このスロットの更新はスタックへの書き込み |
| `c2` 自身 | 通常のオブジェクト参照 | 宛先がヒープと分かれば通常のバリアを使える |
| `c3`、`c4` | スタックとヒープを両方指し得るため interior pointer として報告できる | 宛先の判定が必要なら Checked バリアを使う |

上流の [JIT 設計資料](https://github.com/dotnet/runtime/blob/v10.0.14/docs/design/coreclr/jit/object-stack-allocation.md#L113-L121) はこの三種類の参照を区別している。より保守的な報告や、不要になった値の消去もあり得る。C# の変数名と最終的な GC スロットが一対一に対応するとは限らない。

## 2. JIT によるスタック上のオブジェクトの判定

[.NET 8.0.0](https://github.com/dotnet/runtime/blob/v8.0.0/src/coreclr/jit/jitconfigvalues.h#L516-L520) では `JitObjectStackAllocation` の設定値は既定 0、[9.0.0](https://github.com/dotnet/runtime/blob/v9.0.0/src/coreclr/jit/jitconfigvalues.h#L649-L653) は既定 1。[.NET 10 の解説](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/runtime#stack-allocation) では小さな配列、構造体フィールドを経由した参照、デリゲートの改善が紹介されている。最適化の候補が広がっても、特定の `new` の配置は確約されない。

1. [compiler.cpp](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/compiler.cpp#L4430-L4439) は最適化が有効か確認し、[ObjectAllocator](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L187-L242) が解析、割り当ての変換、参照の書き換えを行う。メソッド外から到達できる可能性を調べる処理がエスケープ解析だ。
2. [サイズとエスケープの判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L1089-L1174) に加え、[ループの可能性があるブロックや複製された箇所](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L1371-L1389) も判定する。参照型では [CoreCLR](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/jitinterface.cpp#L1894-L1917) と [AOT 側のインターフェイス](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/JitInterface/CorInfoImpl.cs#L2205-L2219) がファイナライザーのある型を除外する。
3. [ローカルのフィールドへの代入](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L2058-L2117) を解析できれば、格納先と値の関係をグラフに記録する。一方で [呼び出し先についての知識](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L2195-L2235) が足りなければ、値が外へ流出すると扱われ得る。計測のためにメソッドを追加すること自体が配置を変え得る。
4. [ComputeStackObjectPointers](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L969-L1018) は「スタックを指し得る集合」と「ヒープを指し得る集合」を伝播させる。前者から後者を除くと、スタックだけを指す変数が残る。

### サイズ上限は配列の要素数ではない

[.NET 10](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/jitconfigvalues.h#L669-L678) と [.NET 11](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/jit/jitconfigvalues.h#L721-L731) の `JitObjectStackAllocationSize` は既定で 528 バイト。[配列のレイアウト計算](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/layout.cpp#L941-L992) は要素領域をポインタ幅にそろえ、データ開始オフセットを足す。例えば先頭部分が 16 バイトで参照が 8 バイトなら、64 要素分は `16 + 64 × 8 = 528`、65 要素分は 536 バイト。これはサイズ条件だけを比較した例だ。

[配列の候補判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L1467-L1529) には長さが定数か、型が確定したか、ReadyToRun かという条件もある。[コンパイラ内部では NativeAOT と ReadyToRun が別の判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/compiler.h#L10273-L10286) になっている。ReadyToRun 向けの制限を NativeAOT 全体に広げることはできない。

## 3. 同じ C# の object でも、コンパイラ内部の型が変わる

[スタック上のクラス本体を作る処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L1775-L1818) は型の配置を持つローカルを用意し、初期化と MethodTable の設定を行う。さらに [参照の用途を書き換える処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L2836-L2889) が続く。

| 指す先について判明したこと | RyuJIT の表現 | 意味 |
| --- | --- | --- |
| 通常のヒープ参照 | `TYP_REF` | オブジェクトの先頭を指す GC 参照 |
| スタック上と確定、または null | `TYP_I_IMPL` | ネイティブ整数幅の値として扱える。スタック上の親は GC が移動しない |
| スタックとヒープの両方が候補 | `TYP_BYREF` | オブジェクトの内部も指し得る参照として GC に伝える |

ここで特に元の仮説に近いのが **ローカルの struct の配置情報も書き換えられる** 点だ。[GetNonGCLayout](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L4823-L4834) はサイズとパディングを保ったまま GC 参照を含まない配置を作る。[GetByrefLayout](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L4843-L4867) は参照スロットを byref に変える。[.NET 11 の相当箇所](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/jit/objectalloc.cpp#L2968-L3016) にもこの区別がある。

書き換えるのは、コンパイラが参照先の候補を追跡したローカルの配置だ。**スタック上の親の全フィールドが一律に非 GC になるわけではない。** 親が保持する通常の子参照には [型から求めた GC 配置](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/layout.cpp#L489-L518) があり、[AOT の配置計算](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/JitInterface/CorInfoImpl.cs#L2344-L2377) もオブジェクト参照と byref を区別する。ヒープ上の同じ型の [GCDesc](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/Internal/Runtime/GCDescEncoder.cs#L81-L114) が、このローカルの解析結果で書き換わることもない。

### 配列・ボックス・InlineArray・stackalloc の違い

| 形 | 参照の位置を誰が知るか |
| --- | --- |
| スタックに移された `new object[n]` | [BuildArray](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/layout.cpp#L969-L993) が参照要素ごとにスロットを登録する。参照を含む構造体配列なら要素の配置情報を繰り返しコピーする。 |
| ボックス化された値型 | [割り当て変換](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/objectalloc.cpp#L1582-L1599) はボックス用の配置を作る。ボックス化がソース上にあっても、ヒープに物理的な箱が残るとは限らない。 |
| `[InlineArray]` を付けた構造体 | [NativeAOT の GCPointerMap](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/TypeSystem/Common/Utilities/GCPointerMap.Algorithm.cs#L33-L65) は要素の数だけ参照位置を繰り返す。構造体自体をクラスに埋め込めばその一部はヒープにも置かれる。 |
| C# の `stackalloc` | [C# の言語仕様解説](https://learn.microsoft.com/dotnet/csharp/language-reference/operators/stackalloc) では要素は unmanaged 型に限定される。`stackalloc nuint[n]` に数値を書いても、`object[]` 用の参照配置は生成されない。 |

## 4. GC はスタックとヒープをどう見分けるか

### スロットがどこにあるかと、中身がどこを指すか

[GC 情報のエンコード](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/gcencode.cpp#L4253-L4308) は、構造体ローカルのスロットを走査し、GC 参照を含む位置を記録する。`TYP_BYREF` なら `GC_SLOT_INTERIOR` が加わる。レジスタにある値も [種類を区別して記録](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/gcencode.cpp#L4710-L4731) できる。

ここでいう `GC_SLOT_UNTRACKED` は誤読しやすい。[デコーダー](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/gcinfodecoder.cpp#L1094-L1106) と [ReportUntrackedSlots](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/gcinfodecoder.cpp#L1146-L1165) を見ると、該当するスロットはまとめて GC に報告される。「生存区間を個別に追わない」と「GC に見えない」は異なる。

NativeAOT の [GcEnumObject](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GcEnum.cpp#L68-L96) に着いた時点では、値が格納された場所 `ppObj` と、その値 `*ppObj` がある。

- 通常の参照ならコールバックへ進む。**スロットがスタック上にあることだけでは除外されない。**
- interior pointer なら [PromoteCarefully](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GcEnum.cpp#L17-L35) が、指す先を [走査中のスレッドのスタック境界](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/thread.inl#L92-L96) と比較する。スタック内ならそこで戻る。CoreCLR にも [同じ種類の振り分け](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/gcenv.ee.common.cpp#L198-L210) がある。
- その先の [GCHeap::Promote](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50218-L50252) は範囲内の interior pointer に対して [find_object](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27170-L27237) で包含するオブジェクトを探す。通常の `object` 参照ではこの探索を省く。ヒープの上下限の間にある空白が問題になる理由の一つだ。

`ReadOnlySpan<byte>` は [先頭の byref と長さ](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/ReadOnlySpan.cs#L25-L36) を持つ。RVA データへの byref が通る経路を、同じ数値を `object` として報告する場合の根拠に使うと、この分岐を見落とす。

### NativeAOT の conservative stack scanning

[NativeAOT のフレーム走査](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/thread.cpp#L517-L549) は、通常の列挙に加え、一部のインターフェイス呼び出しなどでシグネチャを把握できない範囲に対して conservative scanning を行うことがある。[その走査](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GcEnum.cpp#L37-L58) は promotion 時にヒープ範囲らしい値を拾い、`INTERIOR | PINNED` として扱う。候補が単なる整数だった場合に、再配置で元のビット列を書き換えないためだ。

スタック全体を conservative scanning の対象にする [別の分岐](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/thread.cpp#L480-L515) もある。これらは `nuint` に退避した可動オブジェクトが生き残るという保証にはならない。[.NET 11 の列挙](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/nativeaot/Runtime/GcEnum.cpp#L68-L90) では、固定されたルートの再配置を省く条件も明示された。

## 5. 元の tagged reference に戻る

`Unsafe.As<nuint, object?>(ref bits)` の 2 型引数版について、[RyuJIT のインポート処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/jit/importercalls.cpp#L5136-L5175) は元の引数をそのまま返す。ここでオブジェクトが新しく作られたり、タグ専用の GC スロットが登録されたりする処理はない。その後のロードやストアの扱いは別に決まる。

| 元の構造体を置く場所 | 何を確認する必要があるか |
| --- | --- |
| ローカル | GC が起こり得る地点まで値が残ったか。残ったならレジスタかスタックか、REF・BYREF・非 GC のどれで扱われたか。 |
| スタックに移されたクラスや配列の中 | 親のアドレスの扱いに加え、子のスロットが GC 情報にどう載ったか。 |
| ヒープ上のクラスや配列の中 | 親の GCDesc、write barrier、子を走査する Mark / Relocate、HeapVerify。 |
| ローカルからヒープへコピー | コピー先の配置とバリア。ローカルで成立した最適化をコピー先にも仮定できない。 |

スタック割り当てが示しているのは、コンパイラとランタイムが参照の意味を共有すれば、ヒープ以外を指す値も扱えるということだ。今回の bit 63 はアプリ側だけが知る規約で、コンパイラのエスケープ解析や GC 情報にはその意味が渡っていない。**ローカルで GC を通過したという観測だけから、ヒープ上の配列でも通過すると推定できない。**

## 読み比べるための上流テスト

- [参照配列を GC の前後で使う例](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/ObjectStackAllocationTests.cs#L434-L441) と [要素を別メソッドへ ref で渡す例](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/ObjectStackAllocationTests.cs#L583-L590)。配列の長さは同じでもアドレスの用途が変わる。
- [構造体の中で配列を使い切る例](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/ObjectStackAllocationTests.cs#L627-L638) と [配列や要素の ref を返す例](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/ObjectStackAllocationTests.cs#L640-L676)。後者には呼び出し元でスタックを上書きしてから読むテストもある。
- [Fields.cs の RunStack4](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/Fields.cs#L186-L207) は名前に Stack が入っているが、検査の期待値は `HeapAllocation()`。複数の `new` のどれがヒープに残ったかまでは、メソッド全体の割り当て量から分からない。
- [テストの測定方法](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/ObjectStackAllocationTests.cs#L243-L266) は戻り値とスレッドの割り当て量の差を調べる。[GCStress 時の条件](https://github.com/dotnet/runtime/blob/v10.0.14/src/tests/JIT/opt/ObjectStackAllocation/ObjectStackAllocationTests.cs#L127-L140) もある。割り当て量がゼロでも、スタック上に実体が残った場合と、[フィールドへの分解で実体が消えた場合](https://devblogs.microsoft.com/dotnet/performance-improvements-in-net-10/#object-stack-allocation) は区別できない。
