# .NET 10 の tagged pointer 仮説を追うためのソース調査ノート

[概要に戻る](README.md) · [タグ付き参照の本編](tagged-reference.md) · [GCDesc](gcdesc.md) · [GCInfo](gcinfo.md) · 調査日 2026-12-12

低い側の境界は [小さい整数と GC の下限](small-values.md) に分けた。v10.0.0〜v10.0.14 の比較、iOS の先頭 4 GiB の保護、セグメント拡張時の下限更新を扱う。

対象は iOS ARM64 の **NativeAOT**。同じ iOS 向けでも Mono AOT は別のランタイムであり、ここで追った GC の分岐を当てはめられない。[Microsoft のランタイム解説](https://learn.microsoft.com/dotnet/maui/deployment/runtimes-compilation) を参照。

リンクは原則 [dotnet/runtime v10.0.14](https://github.com/dotnet/runtime/tree/v10.0.14) に固定した。以下の「範囲外」は **その関数で使う比較がタグ付きの値を上限以上と判定した場合** という条件付きの記述。実機で観測した結果は含まない。

## 1. 仕様とソースを読むときの区別

| 問い | 一次資料と読みどころ |
| --- | --- |
| `object` と `ref T` は同じか | [ECMA-335 第6版](https://ecma-international.org/publications-and-standards/standards/ecma-335/) I.12.1.1.2 は `O` と `&` を区別する。静的データを `ref byte` で読めることから、その位置を `object` として報告できるとは導けない。 |
| `Unsafe.As` が認めているのは何か | [API リファレンス](https://learn.microsoft.com/dotnet/api/system.runtime.compilerservices.unsafe.as?view=net-10.0) の `As<TFrom,TTo>(ref TFrom)` は参照先の型を読み替える。`ref nuint` を `ref object` として読み出す操作で、指されたバイト列に MethodTable が付与されることはない。[unsafe 指針](https://learn.microsoft.com/dotnet/standard/unsafe-code/best-practices) の 第4節は managed pointer、第5節は型の再解釈、第6節は write barrier を扱う。 |
| 1 ワードなら安全か | [.NET のメモリモデル](https://github.com/dotnet/runtime/blob/v10.0.14/docs/design/specs/Memory-model.md) が扱う読み書きの原子性と、格納した値が有効なオブジェクト参照かどうかは独立した問題。 |
| ポインタ比較を整数比較とみなせるか | [C++ 作業草案の関係演算子](https://eel.is/c++draft/expr.rel) は任意の無関係なポインタに符号なし整数の全順序を保証しない。[AAPCS64 2025Q1](https://github.com/ARM-software/abi-aa/blob/2025Q1/aapcs64/aapcs64.rst#pointers) にも異なるタグ間の比較への留保がある。 |
| TBI とほかの上位ビット利用はどう関係するか | [Arm の MTE 解説、3ページ](https://developer.arm.com/-/media/Arm%20Developer%20Community/PDF/Arm_Memory_Tagging_Extension_Whitepaper.pdf#page=3) はアドレス変換とメモリタグの照合を区別する。[Apple の pointer authentication 解説](https://developer.apple.com/documentation/security/preparing-your-app-to-work-with-pointer-authentication) は arm64e における上位ビットの別用途を示す。今回のデータポインタが署名済みだとする根拠にはしていない。 |

## 2. ビルド条件と参照の列挙

- [NativeAOT の CMake](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L39-L68) から共通の GC 実装に入る。[gcpriv.h](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcpriv.h#L134-L149) の `USE_REGIONS` の自動定義は `__APPLE__` を除外する。このため、標準の Apple 向けビルドを Segment 方式として追った。Region と Segment の区別は、Workstation と Server の区別とは別に確認する。
- [NativeAOT の定義](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L254-L269) には `FEATURE_BASICFREEZE`、`FEATURE_CONSERVATIVE_GC`、`VERIFY_HEAP` がある。コンパイルに含まれる機能と実行時に有効な設定を区別する。例えば [HeapVerify の既定値](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcconfig.h#L77-L82) は [HEAPVERIFY_NONE](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcconfig.h#L187-L203)。
- **ヒープ上のフィールド**は [GCPointerMap](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/TypeSystem/Common/Utilities/GCPointerMap.Algorithm.cs#L39-L67) が型とオフセットから記録する。参照を含む入れ子の値型にも再帰する。[GCDescEncoder](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/Internal/Runtime/GCDescEncoder.cs#L81-L114) では、全ワードが参照の値型配列に参照配列と同じ記述方式を選べる。ボックス化した値型では先頭のポインタ分を考慮する。どちらもタグごとに配置記述を切り替える仕組みを持たない。
- **スタックやレジスタ**は [GcScanRoots](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/gcenv.ee.cpp#L94-L133) → [Thread のフレーム走査](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/thread.cpp#L513-L536) → [コードマネージャーによる列挙](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GcEnum.cpp#L118-L140) → [GcEnumObject](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GcEnum.cpp#L68-L96) の順に追える。通常のオブジェクト参照はコールバックに渡る。`GC_CALL_INTERIOR` が立つ byref 用の分岐と区別する。ローカル変数の全生存期間に同じスタックスロットがあるとは仮定しない。

## 3. Segment 方式の上下限は何を表すか

一つの `low` と `high` が全処理で共有されると考えると読み誤る。

| 境界 | 決まり方と用途 |
| --- | --- |
| `g_gc_lowest_address` と `g_gc_highest_address` | [管理表の拡張](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9651-L9708)では新しいセグメントを含むように上下限を求め、次の拡張に備えて範囲を余分に広げる場合がある。[反映箇所](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9877-L9910)と[ルート入口の比較](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L8473-L8493)を参照。 |
| `lowest_address` と `highest_address` | ヒープごとに [card table の情報から取得](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L10044-L10066)する。[既存の読み取り専用セグメントとの交差](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L10107-L10122)も確認する。 |
| `gc_low` と `gc_high` | [Segment 方式の収集対象](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L22749-L22761)。最大世代を収集するときはヒープの上下限、若い世代だけなら対象世代の開始位置から ephemeral segment の予約末尾まで。 |
| `background_saved_*` | [バックグラウンド GC 用に保存した境界](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L24790-L24808)。走査中の最新のグローバル境界と一致するとは限らない。 |
| `g_ephemeral_low` と `g_ephemeral_high` | [ARM64 の write barrier](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L124-L144)が若い世代を指し得るかの判断に使う。書き込んだ値の型や、次の full GC の対象範囲を証明するものではない。 |

[Unix の GetVirtualMemoryMaxAddress](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/unix/gcenv.unix.cpp#L1232-L1249) は対象の 64 ビット分岐で `2^47` を近似値として用いる。[拡張側のコード](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9675-L9683) は実際に必要な上限がそれを超える場合も扱う。これを iOS のユーザー空間の厳密な上限とは扱えない。

[is_in_find_object_range](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L8473-L8494) の上限は常に `g_gc_highest_address` ではない。`USE_REGIONS` と `FEATURE_CONSERVATIVE_GC` が両方定義されるビルドでは `bookkeeping_covered_committed` に変わる。NativeAOT は [FEATURE_CONSERVATIVE_GC を定義する](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L254-L256)ので、Region 方式の NativeAOT はこの分岐を通る。v11 の [同じ関数](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gcinternal.h#L132-L153)も同条件だ。Region 方式のヒープ上の子には [is_in_heap_range](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27280-L27294) と対象世代の確認を使い、Segment 方式の `gc_low`/`gc_high` とは経路が違う。

## 4. Mark と Relocate の分岐

| 経路 | ソースで確認した順序 |
| --- | --- |
| ルート | [Promote](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50211-L50251) と [Relocate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50283-L50314) は `is_in_find_object_range` を先に呼ぶ。入口で外れれば `heap_of` より前に戻る。 |
| ヒープ上の子参照 | [mark_object_simple](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L28430-L28464) は入口のオブジェクトとフィールドから得た子を異なるオーバーロードに渡す。子に使う [2 引数版 queue_mark](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27778-L27812) が範囲を検査する。[1 引数版](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27749-L27776) はマークビットを実際に調べる。関数名だけでは検査の有無を判定できない。 |
| 複数ヒープ | Segment 方式の 2 引数版では先に [heap_of_gc](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27150-L27161) を呼ぶ分岐がある。[マッピング表の入口](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4628-L4644) は `FEATURE_BASICFREEZE` 有効時に範囲外で戻る。ヒープ 0 にフォールバックした後にも対象範囲の比較がある。 |
| 参照の更新と demotion | [reloc_survivor_helper](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36628-L36649) は [relocate_address](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36442-L36469) の後に [check_demotion_helper](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36582-L36625) を呼ぶ。前者が早期 return しても後者は実行される。Segment 方式では demotion の対象範囲、Region 方式ではヒープ範囲を先に見る。 |
| カード走査 | [mark_through_cards_helper](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L42136-L42198) は Region 側で ephemeral 範囲を確認してから世代を取得する。Segment 側では `gc_low` と `gc_high` でコールバックを絞り、別途世代間参照を集計する。 |
| バックグラウンド GC | [background_promote](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L28829-L28855) はルート入口と保存範囲を検査する。子に使う [background_mark](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27371-L27404) は範囲を確認してからマーク配列を扱う。ただし [呼び出し元](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L28590-L28605) に `Prefetch(o)` が先行する箇所がある。 |

最後の点は「比較より前に何も起きない」という説明への留保になる。[ARM64・Unix の Prefetch](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27651-L27682) は `__builtin_prefetch`。プリフェッチのヒントと、オブジェクトの型情報をロードして使用する処理は区別したい。

### 範囲内に紛れ込むと何が起き得るか

通常のマーク処理は [marked と set_marked](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L11710-L11711) を介して [オブジェクトの先頭ワードを読み、マークビットを書き込む](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4847-L4861)。したがって、無関係な静的データがこの地点まで来ると、先頭ワードの内容次第で書き込みまで進み得る。読み取り専用領域ならそこで失敗する可能性がある。これは条件付きの推論である。

正規の Frozen Segment には [登録時の範囲判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L10194-L10208) があり、[ルート走査より前](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L30334-L30348) に [領域のマーク処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L31451-L31478) がある。一般の RVA データにこの処理を期待できない理由がここにある。

## 5. 参照の代入と配列コピー

比較命令が同じでも、境界の設定で結果が変わる。特に [Segment 方式の Server GC と Windows x64 の例](write-barriers.md) では、bit 63 が立つ値でもカード更新側へ進む場合がある。

[ARM64 の RhpAssignRefArm64](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L265-L275) は `stlr` で値を書き込んでからマクロに入る。[マクロ本体](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L106-L144)では、条件付きのシャドウ更新と software write watch の処理がカード判定より前にある。

| 値 `v` の位置 | `ccmp` と `bhs` の結果 |
| --- | --- |
| `v < low` | 最初の `hs` が偽。`NZCV = 0b0010` が選択され、`C = 1` で分岐する。 |
| `low ≤ v < high` | 上限との比較で `C = 0`。カード更新側に進む。 |
| `high ≤ v` | 上限との比較で `C = 1`。カード更新を飛ばす。 |

命令の読み方は [Arm の CCMP 解説](https://developer.arm.com/community/arm-community-blogs/b/architectures-and-processors-blog/posts/if-conversion-within-dotnet-part-1) と [A64 の条件コード表、43ページ](https://developer.arm.com/-/media/Files/pdf/graphics-and-multimedia/ARMv8_InstructionSetOverview.pdf#page=43) を参照。

一方、同型配列の高速コピー経路は次のように続く。

1. [Array.Copy](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/Array.cs#L369-L390) は `ContainsGCPointers` を見て [Buffer.BulkMoveWithWriteBarrier](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/Buffer.cs#L172-L197) を選ぶ。
2. [NativeAOT の Buffer](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Buffer.NativeAot.cs#L19-L25) から [RhBulkMoveWithWriteBarrier](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCMemoryHelpers.cpp#L45-L69) に入り、コピーの方向を決め、コピー先がヒープ内なら一括バリアを呼ぶ。
3. [InlinedBulkWriteBarrier](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCMemoryHelpers.inl#L282-L318) はコピー先のアドレスとバイト数からカード範囲を求める。要素ごとに参照値を選別しない。

そのため、同じタグ付き値を1 個ずつ代入した場合と、配列ごとコピーした場合で、カードが汚れる条件は異なる。隣の正常な参照への書き込みでも同じカードが汚れ得る。カード更新の省略だけを根拠に、対象フィールドが後で走査されないと結論することはできない。

## 6. 型情報を読みに行く経路

### HeapVerify の呼び出し元

当初の候補だった [verify_partial の本体](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L48392-L48436) に非 null の子を読む処理はある。しかし [gc.cpp 内の呼び出し箇所](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L35051-L35058) はコメントアウトされている。実際の呼び出しを説明するには次の経路が強い。

1. [GC 開始時の判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L24685-L24693) で `VERIFY_HEAP` があり、`HEAPVERIFY_GC` が有効かつ事後限定でなければ `verify_heap(TRUE)` に進む。[終了側の呼び出し](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L23073-L23083) もある。
2. [verify_heap](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49041-L49063) がオブジェクトごとに `deep_verify_obj` を設定し、[NativeAOT 用の ValidateHeap と Validate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4779-L4838) に渡す。
3. `deep_verify_obj` が true の場合、 [ValidateObjectMember](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49215-L49236) が非 null の子に `method_table(child_o)` を適用する。ここに通常のルート入口と同じ範囲判定はない。
4. [マクロ](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L5026-L5030) → [CObjectHeader](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4847-L4850) → [NativeAOT Object の先頭フィールド](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/ObjectLayout.h#L39-L53) とたどれる。[SanityCheck](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/inc/MethodTable.h#L339-L347) は [MethodTable::Validate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/MethodTable.cpp#L19-L43) を呼ぶ。型情報のアラインメントやサイズまで調べる。ただし、調べるのは子の先頭ワードから得た MethodTable の妥当性だけで、子が GC ヒープ内のオブジェクトかや子の境界・サイズは見ていない。`verify_heap` のカード検査も [check_need_card](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L48692-L48700) で範囲外の子にはカードを要求しない。そのため、範囲外の子でも先頭ワードが有効な MethodTable を指して検査を通れば、`ValidateObjectMember` はエラーにしない。

設定の読み出しは [GCToEEInterface](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/gcenv.ee.cpp#L770-L786) と [RhConfig](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/RhConfig.cpp#L170-L184) を参照。検証コードがビルドに含まれることから、通常起動で毎回この経路を通るとは言えない。逆に、最適化した Release ビルドかどうかだけでも有効状態は決まらない。

子の読み取り違反の扱いは CoreCLR と NativeAOT で分かれる。CoreCLR の [Object::ValidateInner](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/object.cpp#L528-L629) は `ValidateObjectMember` の呼び出しを `EX_TRY` で囲み、`EX_CATCH` から [CHECK_AND_TEAR_DOWN](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/object.cpp#L476-L483) を経由して `EEPOLICY_HANDLE_FATAL_ERROR(COR_E_EXECUTIONENGINE)`（`0x80131506`）を呼ぶ。NativeAOT の [CObjectHeader::Validate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4787-L4833) は共有 GC 側にあり、[ValidateObjectMember を直接呼ぶ](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4821-L4824)だけで同種の例外捕捉を持たない。そのため読み取り違反がそのまま終了し、終了コードは `0xC0000005` になる。Windows x64 の `coreclr.dll` と NativeAOT 実行ファイルを逆アセンブルすると、どちらの `ValidateObjectMember` も子の値を null 検査した後、`movq (%rcx), %rcx` で子の先頭ワードを読む。CoreCLR の `ValidateInner` には読み取り違反を捕まえて `0x80131506` を設定する経路があり、NativeAOT の `0x80131506` は後続の型情報検査の失敗側にだけ置かれている。

`_DEBUG` が定義されたネイティブビルドでは、通常の範囲外ルートを除いても Validate が入る。v10.0.14 の [IsPromoted2](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49923-L49973) は弱参照の非 null 値に `Validate` を呼ぶ。v11.0.0 では [Promote](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/interface.cpp#L1082-L1106) と [background_promote](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/background.cpp#L501-L530) の範囲外分岐にも、`_DEBUG` のとき非 null かつ `GC_CALL_INTERIOR` でない場合の `Validate` が加わった（[v11 Promote の分岐](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/interface.cpp#L1097-L1106)・NativeAOT の [Validate](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gcinternal.h#L925-L945)）。なお v11 の [Relocate](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/interface.cpp#L1160-L1171) は範囲外で早期 return のままだ。

### 暗黙の呼び出しと診断

- [ValueType.Equals](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/ValueType.cs#L50-L90) はフィールド比較で `thisField.Equals(thatField)` を呼び得る。[GetHashCode の参照型分岐](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/ValueType.cs#L160-L174) は非 null の値をハッシュに加える。通常参照の同一性を表すハッシュに可動アドレスをそのまま使うと、移動後に値が変わる点にも注意する。
- [DiagWalkObject と DiagWalkObject2](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L53298-L53331) は非 null の子の値、またはそのスロットをコールバックへ渡す。渡す段階には同じ範囲判定がない。受け取ったプロファイラーやダンプツールがどこまでたどるかは個別に調べる必要がある。

## 7. GCHandle と世代問い合わせ

次の表はラッパーをボックス化して渡す場合と区別し、**中身の疑似参照を直接渡した場合**の関係箇所を示す。各 API がそのような入力を受け付けるという保証はない。

| 種別 | 分かったこと |
| --- | --- |
| Normal | [通常のハンドル走査](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/objecthandle.cpp#L1106-L1146) は [PromoteObject](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/objecthandle.cpp#L341-L352) から渡されたコールバックを呼ぶ。作成・更新・破棄を含む全処理の検証は残る。 |
| Weak | [短い弱参照の走査](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/objecthandle.cpp#L1641-L1674) → [CheckPromoted](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/objecthandle.cpp#L361-L381) は `IsPromoted` が偽のときだけクリアする。[IsPromoted2](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49918-L49969) の範囲外分岐では真になり得る。これはマーク済みビットを実際に確認したことを意味しない。`_DEBUG` のネイティブビルドでは、非 null の値に対して `Validate` も呼ぶ。 |
| Pinned | [GCHandle のコンストラクター](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/GCHandle.cs#L34-L55) は割り当て前に [Marshal.IsPinnable](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/InteropServices/Marshal.NativeAot.cs#L178-L181) を呼ぶ。非 null なら MethodTable の `ContainsGCPointers` を読む。 |
| 世代の問い合わせ | [GC.GetGeneration](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/System.Private.CoreLib/src/System/GC.NativeAot.cs#L81-L86) → [RhGetGeneration](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCHelpers.cpp#L195-L198) → [WhichGeneration](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50011-L50032)。`INT32_MAX` を [ハンドル表で最大世代に変換する例](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/handletable.cpp#L27-L33) もある。 |

## 8. .NET 内にある三つのタグの前例

| 場所 | タグの所有者と読み手 |
| --- | --- |
| [GCHandle の最下位ビット](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/GCHandle.cs#L47-L55) | `IntPtr` のハンドル値に固定フラグを付ける。[取り出す側](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/GCHandle.cs#L182-L186)もフラグを知っている。 |
| [NativeAOT の静的領域の初期化](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Common/src/Internal/Runtime/CompilerHelpers/StartupCodeHelpers.cs#L188-L238) | イメージ内の初期化前の値にフラグがある。起動処理がマスクして固定オブジェクトを確保し、管理対象の配列には正規の参照を入れ、元の領域も更新する。 |
| [GC のマークビット](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4728-L4736) | GC 自身がオブジェクト先頭の型情報ポインタに使う。[取得側](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4847-L4861)も予約ビットを除去する。 |

比較のポイントは、**タグが付いている間に、そのワードを誰が、何型の値として読むか**。今回の仮説ではアプリ側だけがタグを知り、GC の記述や標準ライブラリからは終始 `object` フィールドに見える。

## 9. 元資料の版との照合と残る問い

元資料の [v10.0.0 の ARM64 write barrier](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/runtime/arm64/WriteBarriers.S#L125-L144) は v10.0.14 とファイル全体の SHA-256 が一致した。比較命令は両版とも 129–131 行。v10.0.0 でも [Apple の除外条件](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/gc/gcpriv.h#L143-L149)、[Promote](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/gc/gc.cpp#L50140-L50154)、[Relocate](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/gc/gc.cpp#L50212-L50223)、[WhichGeneration](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/gc/gc.cpp#L49940-L49961)、[コメントアウトされた呼び出し](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/gc/gc.cpp#L35006-L35012) を確認した。GC 全体の同一性は仮定していない。

次の調査で切り分けたい問いを優先順に残す。

1. **比較の実体**。対象の iOS 向けランタイムとビルド設定を特定し、ルート、子参照、再配置それぞれで上位ビットのマスクや比較幅の変更があるか。
2. **配置の実態**。実際の静的データの位置、登録済み Frozen Segment、GC の各境界はどう重なり、管理表の拡張前後で判定が変わるか。
3. **成功をどう判定するか**。通常の参照が実際に移動して更新されたか。静的データのビット列は保持されたか。タグなしの対照と結果が異なるか。GC が完走した事実だけでは三つを区別できない。
4. **追加の読み手**。[リフレクションの引数領域と LOH / POH の再配置](reference-storage.md) は別紙で追った。診断コールバックの受け手、リフレクションによる private フィールドの取得、ハンドルの作成から破棄までに、子の参照先を直接読む箇所がほかにもあるか。
