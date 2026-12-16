# 動かない領域に置いた参照は誰が更新するのか

[調査概要](README.md) · [Object Stack Allocation](object-stack-allocation.md) · .NET 10.0.14

配列に 1 ワードの参照を並べる場面を考える。親のデータ領域が移動しなくても、要素に格納した子への参照は移動後に更新する必要がある。.NET 本体には、スタック上の生のメモリを参照スロットとして一時的に登録する、今回の仮説に近い例がある。

[macOS ARM64 の .NET 10.0.3 での実測](experiments/ReferenceLab/README.md)では、固定した親配列の中で子への参照だけが更新された。[GCDesc の読み取り](gcdesc.md)では、その参照を含む構造体配列の走査間隔も確認した。以下では v10.0.14 のソースを追う。

## NativeAOT のリフレクションは stackalloc した領域をどう使うか

[DynamicInvokeInfo.InvokeWithManyArguments](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/DynamicInvokeInfo.cs#L404-L445) は、引数数の 2 倍の `IntPtr` をスタックに確保し、全体をゼロクリアする。引数が 3 個なら次のような配置になる。

| スロット | 0, 1, 2 | 3, 4, 5 |
| --- | --- | --- |
| 用途 | 引数のコピー | 引数への byref |
| 登録 | `areByRefs: false` | `areByRefs: true` |
| 走査時の種別 | `GCRK_Object` | `GCRK_Byref` |

二つの範囲を登録した後で、前半を `Unsafe.As<IntPtr, object?>` 経由で `Span<object?>` として扱う。呼び出しと必要な書き戻しを終えると、`finally` で後半、前半の順に登録を外す。引数が少ない場合には [型付きのローカルや InlineArray](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/DynamicInvokeInfo.cs#L852-L872) を使える。

- [GCFrameRegistration](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/thread.h#L68-L75) は先頭、要素数、interior の可能性を持つ。[登録・解除](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCHelpers.cpp#L727-L746) は [スレッドごとのリスト](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/thread.inl#L117-L126) を操作する。
- [Thread::GcScanRoots](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/thread.cpp#L569-L578) は登録された全スロットに対し、登録単位のフラグで `GCRK_Object` か `GCRK_Byref` を決める。スロットのビット列を見て型を決める処理はない。

この例で重要なのは、**まだ有効な参照の入っていない領域をまず null で初期化し、どの範囲がどの種類の参照になるかを先に GC と共有している**ことだ。`Unsafe.As` による読み替えと、参照を追跡できるようにする処理を別々に確認できる。これらはランタイム内部の仕組みで、任意の整数を有効なオブジェクトとして認識させる機能はない。

## SOH・LOH・POH の配列

Segment / Region が GC ヒープの管理方式を表すのに対し、SOH・LOH・POH はオブジェクトの割り当て先を区別する。例えば Segment 方式でも LOH がある。

| 配置 | 親の位置 | ヒープ上の子への参照 |
| --- | --- | --- |
| スタック上の型付きローカル | フレームの存続中は GC による移動なし | GC 情報や明示的な登録に従って報告する |
| SOH（Small Object Heap） | compaction で移動し得る | [親の参照スロットを列挙](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36628-L36655)して更新する |
| LOH（Large Object Heap） | compaction の有無で経路が異なる | どちらにも要素の更新経路がある |
| POH（Pinned Object Heap） | 親を移動させない | [.NET 10 は POH 内の参照を許す](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcpriv.h#L219-L225)。要素が指す子は独立して動き得る |
| 通常の RVA データ | イメージの配置と寿命に依存 | バイト列に参照の数値を書いても、GC は自動でその位置を追跡しない |

### 配列の中身が参照と分かる地点

[NativeAOT の GcAllocInternal](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCHelpers.cpp#L508-L521) は型情報から `ContainsGCPointers` を読み、参照があれば `GC_ALLOC_CONTAINS_REF` を立て、ゼロ初期化を省略できるフラグを外す。`AllocateUninitializedArray` という API 名だけで、参照スロットに未初期化データが残ると推測できない。

通常の配列は [要素サイズと個数を加えた全体サイズ](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCHelpers.cpp#L549-L562) で LOH の条件を判定する。[既定のしきい値は 85,000 バイト](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcinterface.h#L243-L247) で、[GC 設定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcconfig.h#L80-L83) も関係する。8 バイトの要素なら 11,000 個で要素部分だけで 88,000 バイトになる。これは既定しきい値を超える例で、境界の最小要素数を求めたものではない。

[GC.AllocateArray の pinned 指定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/GC.NativeAot.cs#L845-L869) は POH フラグを渡す。[GC 内部の割り当て分岐](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50665-L50678) では [LOH と POH のフラグ](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcinterface.h#L1092-L1096) を見たうえで、POH 指定があればそちらを選ぶ。既存オブジェクトを [GCHandleType.Pinned で固定する場合の検査](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/GCHandle.cs#L34-L55) とは入口が違う。

### 親が動かなくても子のスロットを訪れる

GC 内で LOH と POH をまとめて扱うコードには `UOH`（User Old Heap）という名前が出てくる。

1. **若い世代の収集**では、[Mark 側](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L30432-L30443) と [Relocate 側](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L37480-L37499) の両方に、UOH 上の世代間参照をカードから調べる経路がある。
2. **full GC の Relocate phase**では、[LOH compaction の有無と POH で分岐](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L37500-L37516)する。compaction を行わない LOH と POH は [relocate_in_uoh_objects](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L47424-L47460) で参照スロットを列挙する。
3. **LOH compaction を行う場合**は [relocate_in_loh_compact](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L32080-L32132) がマーク済みの親を走査する。イベント用の [集計ヘルパー](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L32069-L32077) を通る場合も、通常の [reloc_survivor_helper](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36628-L36634) に合流する。compaction の要求と [実際に compaction を行う条件](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L34557-L34571) は別に記録したい。

合流先は [relocate_address](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36442-L36469) と [demotion の判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36582-L36625)。子の値がそれぞれの範囲外と比較されるなら、その分岐で移動量の適用やカードの設定を免れ得る。親が固定されているから子も検査されない、という説明はこのコードと合わない。

### 配列そのものへの参照と、配列要素への ref

LOH 上の配列の途中を指す `ref T` には別の経路もある。[GCHeap::Relocate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50320-L50352) は interior フラグがあり LOH compaction 中で、LOH 候補と判定した場合に [find_object](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27184-L27218) を呼ぶ。包含するオブジェクトが見つかれば、先頭との距離を保存し、先頭を再配置してから距離を足し直す。

ここで復元するのは **同じオブジェクト内のオフセット**。アプリがオブジェクト参照の上位ビットに付けたタグを保存・復元する規約はこの経路にはない。
