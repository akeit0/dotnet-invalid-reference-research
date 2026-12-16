# .NET の object フィールドに参照とタグ付きアドレスを同居させられるか

[全体の概要](README.md) · [参照と整数を別々に保存した実験](experiments/ReferenceLab/README.md)

**調査メモ｜.NET 10 NativeAOT・iOS ARM64 を中心に .NET 8〜11 を比較｜2026-12-12**

GC が移動させるオブジェクトと、実行ファイルに埋め込んだ静的データ。この二つを、64 ビットの 1 ワードに収められるだろうか。ここでは **通常のオブジェクト参照はそのままにして、静的データのアドレスにだけ bit 63 を立てる案**を調べる。

**GC は同じ値を処理ごとに違う意味で扱う。** 通常のルート走査は範囲外ならそこで戻る。weak handle の処理では生存しているものとして扱うことがある。`ValidateObjectMember` ではオブジェクトとみなして先頭を読む。最初の経路を通せても、残りの経路で何が起こるかは別に調べる必要がある。

本編では [dotnet/runtime v10.0.14](https://github.com/dotnet/runtime/tree/v10.0.14) を基準に、公開仕様、ソース、上流のテストコードを照合した。iPhone 実機での実行と配布バイナリの逆アセンブルは未実施。Windows でのクラッシュについては[実験ノート](experiments/README.md)に記録した。

### 問い別の調査資料

| 資料 | 分かったこと |
| --- | --- |
| [Satori GC と小さい整数](satori.md) | 先頭 1 GiB は未使用。iOS の先頭 4 GiB 保護下では 32 bit 全域が管理ページ外。ARM64 の所属判定は bit 63 で変わらない。 |
| [小さい整数は何 bit まで範囲外か](small-values.md) | iOS ARM64 の 16 KiB ページでは v10.0.14 の通常走査で 14 bit。元の v10.0.0 は下限更新時の等号の扱いが異なる。 |
| [Segment と Region の環境差](gc-environments.md) | .NET 11 で macOS は Region に移る。iOS と Mac Catalyst は Segment のまま。外部 GC でも方式が変わる。 |
| [Object Stack Allocation](object-stack-allocation.md) | スタックとヒープの両方を指し得る変数を、JIT がどのように GC に報告するかを公式テストから追える。 |
| [動かない親と移動する子](reference-storage.md) | NativeAOT がスタック上の参照を明示登録する例と、大きな配列や固定配列の子を更新する処理がある。 |
| [write barrier の比較](write-barriers.md) | Segment 方式の Server GC では、bit 63 を立ててもカード更新側に進む。 |
| [タグ付き参照を C# で動かす](experiments/README.md) | Windows x64 の CoreCLR と NativeAOT で通常の GC 経路は通過。CoreCLR の配列への代入と WeakReference、両方の HeapVerify で落ちる。 |
| [関数別のソース調査ノート](sources.md) | Mark、Relocate、HeapVerify、GCHandle、.NET 内部でのタグの利用例を行番号から追える。 |

## 1. 何を 1 ワードに入れるのか

`struct` の唯一のフィールドを `private object? _value` と仮定する。`p` はロード後の静的データの先頭アドレス、`T = 1UL << 63` とする。以下は配置を説明するための架空の値。

| 内容 | フィールドに置きたいビット列 | 読み手の意図 |
| --- | --- | --- |
| 空 | `0x0000_0000_0000_0000` | `null` |
| 通常の参照 | `0x0000_0002_0000_0100` | 生存管理と移動後の更新を GC に任せる |
| 静的データ | `0x8000_0001_2345_6780` | `T` を取り除き、`0x0000_0001_2345_6780` からデータを読む |

ここでいう「RVA アドレス」には二つの段階がある。CLI の [FieldRVA 表](https://github.com/stakx/ecma-335/blob/master/docs/ii.22.18-fieldrva-0x1d.md) が持つのはイメージ内の初期値の相対位置だ。NativeAOT の [FieldRvaDataNode](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/FieldRvaDataNode.cs#L19-L44) はそのバイト列を読み取り専用セクションに出力する。表の `p` は最終的な配置先の仮想アドレスを指す。元の PE 内の相対値をそのまま使う想定ではない。

この表現には、通常の参照と元の `p` の bit 63 がともに 0 であること、復元時までデータが存在すること、長さと型を別途知っていることが要る。可動オブジェクトのアドレスにタグを付けると、今回利用したい範囲判定によって、その参照自身が生存管理や移動後の更新から漏れ得る。

## 2. ヒープの下限が変わるとタグの効果が見える

仮に GC の判定が上位ビットを含む 64 ビットの符号なし比較で、対象区間が `[low, high)` だとする。タグを付けた値は必ず 2⁶³ 以上になる。そこで静的データの位置を固定し、ヒープの管理範囲だけを広げてみる。

| 判定対象 | 拡張前 | 拡張後 |
| --- | --- | --- |
| `low` | `0x0000_0002_0000_0000` | `0x0000_0001_0000_0000` |
| `high` | `0x0000_0003_0000_0000` | `0x0000_0003_0000_0000` |
| `p` | 下限未満 | **範囲内** |
| `p OR T` | 上限以上 | 上限以上 |

拡張前はどちらも範囲外なので、GC を何度通してもタグの効果を区別できない。拡張後に差が出る。区間が広がっても、その中にある全部のページが GC オブジェクトで埋まるわけではない。

この仮定に対応するコードがある。Segment 方式では管理表の拡張時に [新しい上下限を計算](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9651-L9708)し、[それまで範囲外にあった読み取り専用セグメントの重なりを再判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L10107-L10122)する。さらに full GC では [そのヒープの上下限が収集範囲になる](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L22749-L22761)。**既存の静的データが実際の iPhone でこの配置になったという観測はない**。ここで示したのは、両者を区別できる条件だ。

### Frozen Object ならどうなるか

NativeAOT には、イメージ中に配置した本物のオブジェクトもある。[FrozenObjectNode](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/FrozenObjectNode.cs#L13-L43) は MethodTable の位置を考慮し、起動時に [Frozen Object 領域を GC に登録](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Common/src/Internal/Runtime/CompilerHelpers/StartupCodeHelpers.cs#L146-L162)する。Segment 方式の GC には、範囲内に入った登録済み領域のオブジェクトを [あらかじめマークする処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L31451-L31478)まである。

`GCHeap::WhichGeneration` は `FEATURE_BASICFREEZE` が有効なとき、範囲外なら直ちに `INT32_MAX` を返す。Segment 方式では範囲内でも Frozen Segment に属すれば同じ値を返す。[この判定順序](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50011-L50031)から、戻り値だけでは登録の有無を区別できない。任意の静的バイト列が Frozen Object の資格を得たと解釈することもできない。

### スタックが区間の中に入ったら

[NativeAOT の実装コメント](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/gcenv.ee.cpp#L395-L412) は、GC セグメントがスタックを両側から挟む配置を明示的に想定している。そこで、スタック上のオブジェクトへの参照も上下限の比較だけで処理できるのか、という疑問が生じる。

答えの一部は JIT 側にある。スタックを指すと確定した値は、親への GC 参照として報告せずに済む。分岐次第でヒープも指し得る値は、オブジェクト内部を指せる参照（byref）として報告できる。[NativeAOT の byref 経路](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GcEnum.cpp#L17-L35) は、走査中のスレッドのスタックを指す値を GC に渡す前に除外する。一方、その親が保持する子への通常参照は別途追跡される。この区別を可能にする情報が、アプリ独自の bit 63 には付いていない。

## 3. ARM64 では、どこまで断言できるか

GC は古い世代から若い世代への参照を見落とさないよう、書き込み先を含む小区画（カード）に印を付ける。ここで見る write barrier は、その印が必要かを判断する。これとは別に、Arm にはアドレス変換時に上位バイトを無視する Top Byte Ignore（TBI）という機能がある。

| 見ているもの | 確認できたこと |
| --- | --- |
| ARM64 の参照の代入 | [write barrier](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L124-L144)は `cmp`、`ccmp`、`bhs` で値を符号なし比較する。上限以上ならその経路のカード更新を飛ばす。 |
| GC 本体 | [ルートの範囲判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L8473-L8493)は C++ の `uint8_t*` 同士を比較する。実際の比較命令と上位ビットの扱いは対象バイナリで未確認。 |
| CPU によるアドレス変換 | TBI が有効な対象アドレスでは変換時に上位 8 ビットを無視する。レジスタの整数比較は全幅のまま。 |

もう一つ確認すべきなのが比較相手だ。[Segment 方式の Server GC の初期化](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L15542-L15559) では、共通の write barrier に下限 1、上限は全ビット 1 を渡す。冒頭のタグ付き値はこの区間内にある。したがって「符号なし比較をする」から「カード更新を必ず飛ばす」とは言えない。これは前節の Mark 用の上下限とは別の値だ。

特に注意したいのは [Arm の AAPCS64「Pointers」](https://github.com/ARM-software/abi-aa/blob/2025Q1/aapcs64/aapcs64.rst#pointers) だ。タグ付きアドレスを使う場合、異なるタグを持つポインタ同士の比較・減算の結果は未規定とされる。[「Memory addresses」](https://github.com/ARM-software/abi-aa/blob/2025Q1/aapcs64/aapcs64.rst#memory-addresses) はタグ付きアドレスの利用をプラットフォーム依存としている。Apple も [自社 ABI と標準 ABI の関係](https://developer.apple.com/documentation/xcode/writing-arm64-code-for-apple-platforms) を説明している。手書きアセンブリの結果を、GC 全体の C++ コードへそのまま広げる根拠はない。

**タグを外してから読む設計なら、TBI は必要ない。** むしろ TBI が有効だと、ランタイムが誤ってタグ付き値をオブジェクトとして読んだ際に、静的データの先頭まで到達する可能性がある。先頭 8 バイトを型情報へのポインタとして解釈できる理由はない。読み取りが成功しても型の前提は崩れている。

Apple の [WWDC20、19分03秒以降](https://developer.apple.com/videos/play/wwdc2020/10163/?time=1143) は、Objective-C が最上位ビットでタグ付き値を見分け、`objc_msgSend` で専用の分岐を行う理由を説明している。.NET で同じことをするなら、値を受け取る各処理がどこでタグを識別するかが問題になる。

## 4. 同じ値を別の処理に渡すとどうなるか

以下の「範囲外」は、比較時にタグが残り、その処理の上限以上と判定された場合を指す。

| 処理 | ソースから読める挙動 |
| --- | --- |
| [通常のルートの Mark](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50211-L50242) と [Relocate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50283-L50301) | 入口で戻る。スロットは列挙されるが、この経路では参照先をたどらない。 |
| [weak handle の生存判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49923-L49968) | 通常の範囲外判定で `IsPromoted2` が真になり得る。対象を回収済みと判断する材料にはならない。 |
| [配列の一括コピー](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCMemoryHelpers.inl#L288-L316) | コピー先の範囲に対応するカードを更新する。各要素の bit 63 は検査しない。 |
| [`ValidateObjectMember`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49215-L49236) | 非 null の子をオブジェクトと見なし、型情報を読みに行く。親のフィールドが `private` でも対象になる。 |
| [既定の値型比較](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/ValueType.cs#L50-L90) | フィールド単位の比較で内側の値に `Equals` を呼び得る。 |
| [`GCHandleType.Pinned` を指定したハンドルの作成](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/InteropServices/Marshal.NativeAot.cs#L178-L181) | 内側の値を直接渡すと、固定可能か調べる段階で MethodTable を参照する。 |

`private` で一般コードからの誤用は減らせても、[NativeAOT が生成する GC 用の配置情報](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/TypeSystem/Common/Utilities/GCPointerMap.Algorithm.cs#L39-L65)には参照の位置が残る。配列、ボックス化した値、別のクラスに埋め込んだ値でも同じ論点がある。`Equals` と `GetHashCode` を自前で実装しても、HeapVerify の読み方は変わらない。

## 5. この段階での結論

最も狭く、検証可能な仮説は次のようになる。

> iOS ARM64 向けの特定の NativeAOT バイナリで、GC が上位ビットを含む 64 ビットの符号なし比較を行い、各上限が 2⁶³ 未満なら、bit 63 を立てた静的データのアドレスは、調べた通常の範囲判定で候補から外れる。

この狭い仮説を実際の C# に置き換えた実験を [実験ノート](experiments/README.md) に置いた。Windows x64 の .NET 10.0.14 CoreCLR と NativeAOT では、通常のルート走査・ヒープ内の子の走査・write barrier の後も、タグ付き値のビット列は変わらなかった。一方、`DOTNET_HeapVerify=1` を指定すると小さい値 `1` でもプロセスが落ち、CoreCLR の `object[]` への代入は `StelemRef` の型検査で GC の前に落ちる。この結果は Windows x64 に限る。別途、[ARM64 の対照実験](experiments/Arm64Control/README.md) では、タグ付き整数と通常の参照を別フィールドに置いて GC 前後を比較した。

この仮説と、整数を `object` として保持する操作の正当性は別々に評価する必要がある。[ECMA-335 I.12.1.1.2](https://github.com/stakx/ecma-335/blob/master/docs/i.12.1.1.2-object-reference-and-managed-pointer-types-o-and-ref.md) はオブジェクト参照と managed pointer を区別する。[Microsoft の unsafe コード指針 第5・6節](https://learn.microsoft.com/dotnet/standard/unsafe-code/best-practices) も値型と参照型の間の再解釈を未定義動作として扱う。

次に資料を足すなら、優先度が高いのは **対象バイナリの GC 比較命令** と **ヒープ拡張前後の実アドレス配置**。前者は bit 63 が比較に効くか、後者はそもそも素のアドレスとの違いが出るかに答える。ほかの未確認事項と .NET 内部のタグ利用例は [ソース調査ノート](sources.md) を参照。
