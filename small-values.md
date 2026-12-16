# 小さい整数は何 bit まで GC の下限より小さいか

ここでは標準の Segment GC を扱う。1 GiB 単位で所属を記録する [Satori GC の調査](satori.md) も参照。

**.NET 10.0.14 の iOS ARM64 NativeAOT で GC が 16 KiB ページを使う場合、通常の Segment GC の範囲判定で下限未満といえるのは 14 bit、非 null なら `1〜16,383`。** `0x4000` は既に下限と一致し得る。4 KiB ページでは 12 bit、`1〜4,095` になる。これはソースから導いた条件付きの境界で、実機での最小観測値は未確認。

**元の資料の v10.0.0 には、この結論をそのまま適用できない。** 下限を計算する比較が v10.0.12 で変わった。初期の下限を保てる場合は第4節、旧版で 1 ページを下回る計算については第5節を参照。以下の数値例は特記のない限り v10.0.14 に基づく。

ここでの値 `v` は、上位をゼロにした 64 bit ワード全体の符号なし整数。参照の下位だけを書き換えたり、アドレスに小さいタグを足したりする話は含めない。調査対象は [Apple が Region 方式から外れる構成](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcpriv.h#L143-L149) の初期化成功後。通常のページ単位の予約、アドレスの大小順が保たれる比較、オーバーフローのない計算を前提にする。

| 値全体の幅 | 最大値 | 全域が下限未満になるために必要な下限 | 16 KiB の場合 | 4 KiB の場合 |
| --- | ---: | ---: | --- | --- |
| 1 byte | `0xFF` | `0x100` | 全域 | 全域 |
| 12 bit | `0xFFF` | `0x1000` | 全域 | 全域 |
| 14 bit | `0x3FFF` | `0x4000` | 全域 | 一部 |
| 2 byte | `0xFFFF` | `0x1_0000` | 一部 | 一部 |
| 3 byte | `0xFF_FFFF` | `0x100_0000` | 一部 | 一部 |

「一部」は全域を除外できる根拠がないという意味。例えば現時点の下限が 4 GiB なら 3 byte も全域が外れる。その状態が将来も続くかが問題になる。

## 1. どのページサイズが効くか

Apple の Libc では [`_SC_PAGE_SIZE` は `_SC_PAGESIZE` の別名](https://github.com/apple-oss-distributions/Libc/blob/71bbe350ab79eef58113991d817ccc6165061a64/include/unistd.h#L345-L349) で、[`sysconf` の該当分岐](https://github.com/apple-oss-distributions/Libc/blob/71bbe350ab79eef58113991d817ccc6165061a64/gen/FreeBSD/sysconf.c#L318-L326) は `getpagesize()` を既定の値とする。

[NativeAOT のビルド対象](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L165-L172) に `PalUnix.cpp` と GC の `gcenv.unix.cpp` がある。[`PalInit`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/unix/PalUnix.cpp#L535-L556) が [`GCToOSInterface::Initialize`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/unix/gcenv.unix.cpp#L208-L215) を呼び、`sysconf(_SC_PAGE_SIZE)` の正の戻り値を保存する。取得結果が非正なら `0x1000` にフォールバックする。[`OS_PAGE_SIZE`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/env/gcenv.unix.inl#L9-L17) はこの保存値を読む。一方、[`GC_PAGE_SIZE = 0x1000`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcpriv.h#L6748-L6760) はカードの粒度を決める別の定数。ここを読み違えると 16 KiB の環境でも一律に 12 bit と結論してしまう。

Apple は [iOS Memory Deep Dive](https://developer.apple.com/videos/play/wwdc2018/416/) で典型的なページを 16 KiB と説明している。[仮想メモリの解説](https://developer.apple.com/library/archive/documentation/Performance/Conceptual/ManagingMemory/Articles/AboutMemory.html) には物理ページが 4 KiB でも 64 bit ユーザー空間に 16 KiB を見せる例がある。ここで必要なのは **対象プロセスで GC が取得した値**。ARM64 という命令セット名だけで一意には決まらない。

## 2. セグメントを追加すると、実際の予約より下まで広がる

`L` と `H` を拡張前の `g_gc_lowest_address` と `g_gc_highest_address`、`P` を `OS_PAGE_SIZE` とする。[`is_in_find_object_range`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L8470-L8494) は null を外し、Segment 方式では `L ≤ v < H` を調べる。対応する個別のセグメントがあるかはこの比較には含まれない。

1. [初期化時の分岐](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L14629-L14636) から `reserve_initial_memory` へ進む。[一括確保](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L5534-L5565) なら予約先頭、[分割確保](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L5589-L5601) ならその最小が初期の `L` になる。[`virtual_alloc`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L5785-L5805) の通常予約は [Unix の `mmap` とアラインメント調整](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/unix/gcenv.unix.cpp#L578-L621) を通る。成功した先頭は正で少なくともページ境界に揃う。
2. [`get_segment`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L6094-L6127) が新しく予約した範囲と既存範囲の外端を `grow_brick_card_tables` に渡す。新しい先頭 `A` が `L` より下の場合、[下限の計算](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9658-L9708) は次の式になる。
3. [新しい表の予約・コミット](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9739-L9763) に成功し、[表に下限を記録](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9766-L9770) して、[グローバルな上下限を更新](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9876-L9916) する。候補の計算だけでは下限は変わらない。

```text
S = H - L
D = 2 × S          （S が 200 GiB 以下）
  = S + 100 GiB    （S が 200 GiB 超、64 bit）

A < L の場合
    D ≥ L なら L' = P
    D < L なら L' = min(A, L - D)
A ≥ L の場合
    L' = L
```

`D` はソースの `ps`。これはページサイズではなく、既存の表が覆う範囲から計算する拡張量。**上方向にだけ広がっている間は、いくら `D` が大きくても下限は動かない。**

例えば、拡張前の表が `[5 GiB, 8 GiB)` を覆い、新しい予約が 4.5 GiB から始まるとする。`D = 6 GiB ≥ 5 GiB` なので、表の更新に成功すれば `L' = 0x4000` となる（`P = 16 KiB`）。実際のセグメントを 4 GiB 未満に置く必要はない。これは分岐の算術例で、iOS がこの順に予約を返すことの実証ではない。

## 3. もう一方の分岐で 1 ページ未満に落ちないか

`D < L` の側には [`L - D ≥ P` という assert](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9692-L9700) がある。Release で強制的に切り上げる処理はないので、丸めの由来も確認する必要がある。

- 通常のセグメントは [サイズ検査](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.h#L304-L308) と [64 bit での 2 の累乗への丸め](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L5820-L5865) を通る。[初期の SOH・LOH・POH](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49504-L49533) に加え、追加時も [SOH](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L5909-L5917) は `soh_segment_size` を使い、[LOH・POH](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L18628-L18652) は `align_on_page` を通す。
- 4 KiB と 16 KiB の場合、予約先頭と長さが `P` の倍数なら、初期の `L` と `H` も `P` の倍数。倍増も 100 GiB の加算もこの性質を保つ。上側を切り詰める [Unix ARM64 の計算上の上限](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/unix/gcenv.unix.cpp#L1232-L1242) も 128 TiB でページ境界に揃う。
- したがって `L - D` が正なら最低でも `P`。`A` も正のページ境界なので `min(A, L - D) ≥ P`。もう一方は明示的に `P` を代入する。更新を繰り返してもこの条件は保たれる。

以上から、比較の下側だけで `b` bit の全パターンを除外できる条件は `2^b ≤ L`。`P = 2^14` の場合、`0x3FFF` と `0x4000` の差が決定的になる。`L = P` に達した後は、より低い正のページ境界に新しい予約が来ないので、この経路ではそのままになる。

## 4. iOS の先頭 4 GiB はどこまで効くか

Apple の公開 [XNU の Mach-O ローダー](https://github.com/apple-oss-distributions/xnu/blob/f6217f891ac0bb64f3d375211650a4c1ff8ca1ea/bsd/kern/mach_loader.c#L896-L904) は、hard page zero を要求する ARM64 の 64 bit アドレス空間で `0x1_0000_0000` までの保護を検査する。この検査のある実行環境では、通常の `mmap` で得るセグメント先頭 `A` は 4 GiB 以上。初期の [card table 作成](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L14682-L14690) では [そのまま先頭を保存](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9588-L9595) するので、**初期状態なら 32 bit の全域が下限未満**になる。

一方、`L - D` や `P` はテーブルがカバーするアドレス範囲を示す数値で、その場所へのメモリ予約を求めない。OS の保護と両立する。さらに式から、**一度 `L ≤ 4 GiB` になれば、その後の予約は必ず `A ≥ L` なので下方向の更新は止まる**。1 ページまで必ず下がるわけでも、拡張のたびに少しずつ 1 ページに近づくわけでもない。

同じ `L = 5 GiB` と `A = 4.5 GiB` でも、直前の `H` だけで結果が変わる。以下は `P = 16 KiB`、テーブル更新成功を仮定した計算例。

| 拡張前の `H` | `D = 2(H - L)` | 新しい `L` | 下限未満に収まる整数の幅 |
| ---: | ---: | ---: | ---: |
| 6 GiB | 2 GiB | 3 GiB | 31 bit |
| 7 GiB | 4 GiB | 1 GiB | 30 bit |
| 7.5 GiB | 5 GiB | `0x4000` | 14 bit |
| 8 GiB | 6 GiB | `0x4000` | 14 bit |

したがって通常のサイズ領域では、`A < L` かつ `H ≥ 1.5 × L` が 1 ページを明示代入する分岐の条件。`H - L` は予約間の隙間や拡張時の余裕も含み、アプリの生存オブジェクトの合計サイズからは推定できない。

### 初期の下限が維持される構成

.NET 10 の Segment 方式では [`get_segment` の先頭](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L6025-L6035) に `heap_hard_limit` が非ゼロなら直ちに戻る分岐がある。ここを通る限り [新規予約と表の拡張](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L6094-L6127) に進まない。[設定の再読込](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L54177-L54194) でも `compute_hard_limit` の再実行は Region 側にある。先頭 4 GiB の保護があり、初期化からこの制限が有効なままなら、調べた Segment 経路では 2〜3 byte を含め 32 bit 全域が下限未満に残る。

端末のメモリが少ないだけでこの分岐に入るとはいえない。[NativeAOT の数値設定取得](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/gcenv.ee.cpp#L770-L787)、[設定の既定値](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcconfig.h#L104-L106)、[絶対値](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L53844-L53855)・[割合](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L53904-L53913)・[制限環境での自動計算](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L53916-L53936) を区別する。Apple 向けの [空きメモリ情報](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/unix/gcenv.unix.cpp#L1283-L1292) と [制限環境の判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/unix/gcenv.unix.cpp#L1258-L1275) は別経路で、後者は [cgroup 情報が得られないと制限値 0 を返す](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/unix/cgroup.cpp#L574-L580)。対象アプリの最終設定は未確認。[Microsoft の設定資料](https://learn.microsoft.com/dotnet/core/runtime-config/garbage-collector#heap-hard-limit) も参照。

### ソース上の分岐と観測値の区別

端末の最小値を後で調べるなら、通常のオブジェクトだけで足りる。対象ランタイムの版、`g_pageSizeUnixInl`、`heap_hard_limit`、初期の `L, H`、拡張前の `L, H, A` と更新成功後の `L, H` を対応づける。`L` が下がるのは表の更新時なので、特定のオブジェクトのアドレスや GC 後のヒープ使用量からは判定できない。ここでは実機の最小値、発生頻度、特定アプリでの分岐到達は未測定。

## 5. 元の v10.0.0 では等号の扱いが違う

[dotnet/runtime の各リリース](https://github.com/dotnet/runtime/tags) のうち v10.0.0〜v10.0.14 の 15 タグについて、`grow_brick_card_tables` の `size_t ps = ha-la;` から上限更新の直前までを比較した。下限側の計算は 2 系統に分かれた。

| 調べたタグ | 下方向への更新で `P` を選ぶ条件 | `D = L` での下限候補 |
| --- | --- | --- |
| [v8.0.0](https://github.com/dotnet/runtime/blob/v8.0.0/src/coreclr/gc/gc.cpp#L9572-L9581)・[v9.0.0](https://github.com/dotnet/runtime/blob/v9.0.0/src/coreclr/gc/gc.cpp#L9581-L9590) | `D > L` | 0 |
| [v10.0.0](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/gc/gc.cpp#L9654-L9671) から [v10.0.11](https://github.com/dotnet/runtime/blob/v10.0.11/src/coreclr/gc/gc.cpp#L9670-L9679) | `D > L` | 0 |
| [v10.0.12](https://github.com/dotnet/runtime/blob/v10.0.12/src/coreclr/gc/gc.cpp#L9692-L9701) から [v10.0.14](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L9692-L9701) | `D ≥ L` | `P` |
| [v11.0.0](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/card_table.cpp#L598-L616) | `D ≥ L` | `P` |

旧版も `D > L` なら 1 ページになる。差が出るのは **`A < L` かつ `D = L`**。第4節の表では `H = 7.5 GiB` の行だけに当たる。旧版の式では `min(A, L - D) = 0` となり、直前の assert が要求する条件を満たさない。assert を省いた場合も、候補の計算と表の更新成功は分けて考える。

仮に 0 が下限として反映されたなら [v10.0.0 の比較](https://github.com/dotnet/runtime/blob/v10.0.0/src/coreclr/gc/gc.cpp#L8443-L8458) で `null` は明示的に除外されるが、`1` すら下限未満にはならない。ゆえに **元の v10.0.0 を含めた全版共通の非ゼロ値域は、この下限計算だけからは提示できない**。iOS でこの等号の配置になり、実際に 0 が使われたという観測はない。8・9 系は初版だけを調べた。

v11.0.0 についても [iOS の Segment 条件](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gcpriv.h#L150-L154)、[Unix の初期化](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/unix/gcenv.unix.cpp#L139-L144)、[ページサイズの取得](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/env/gcenv.unix.inl#L11-L21) が対応する。検証用ビルドには次節の違いがある。

## 6. どの処理にこの境界が効くか

v10.0.14 の通常の Segment 走査で `0 < v < P` とする。表の下限は [初回](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L15359-L15365) と [表の切り替え時](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L10056-L10066) に各ヒープの `lowest_address` にも反映される。更新前後で各ヒープの表が違っても、どちらの下限も `P` 以上なら同じ推論が使える。

| 処理 | 比較に使う下限と結果 |
| --- | --- |
| ルートの [Promote](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50211-L50252)・[Relocate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50283-L50301) | グローバルな `L` との比較で戻る。`v = L` はこの比較を通る。 |
| ヒープ内の [queue_mark](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27783-L27810)・[relocate_address](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L36442-L36465) | [全世代なら表の下限、若い世代なら世代の割り当て開始位置](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L22749-L22761) を使う。いずれも `v` は下限未満。 |
| [Background のルート](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L28817-L28847)・[子のマーク](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27389-L27404) | [開始時に保存した境界](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L24790-L24807) も `P` 以上。マーク本体に進まない。呼び出し側には [比較より前の Prefetch](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L28592-L28606) もある。 |
| [ARM64 の参照の代入](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L124-L144) | カード判定は別の下限を使う。[Segment の複数ヒープ構成](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L15542-L15558) では下限が `1` なので `v = 1` でもカード更新側に進む。カード位置を決めるのは書き込み先。 |
| [v10 の HeapVerify](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49215-L49236)・[v11 のデバッグ時の Promote](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/interface.cpp#L1097-L1106) | 前者は非 null の子の型情報を読み、後者は範囲外の非 null の通常参照も検証する。小さい値にも適用される。 |

複数ヒープの場合は、比較の前に [`heap_of_gc` や `heap_of`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27137-L27162) を呼ぶ箇所もある。[NativeAOT が定義する `FEATURE_BASICFREEZE`](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L254-L256) の下で [範囲外のマッピング検索](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4628-L4644) は 0 を返し、呼び出し側はヒープ 0 を選ぶ。これを無効にした別構成に表をそのまま移すことはできない。

一方、`v ≥ L` で一次判定を通っても必ずマークされるとは限らない。ただし通常の `object` 参照では interior pointer 用の `find_object` による絞り込みを期待できず、[実際のマーク処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L27749-L27776) は [オブジェクトの先頭にある型情報](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4847-L4861) を使う。[Microsoft の unsafe コード指針](https://learn.microsoft.com/dotnet/standard/unsafe-code/best-practices) も整数と参照型の再解釈を保証していない。**有効な `object` として扱える非ゼロの整数を示したものではない。**

## 7. 14 bit の値域に何通り入るか

`L = 0x4000` のとき、下限未満のワードは 16,384 通り。`0` を `null` 専用にすると残りは **16,383 通り**。14 bit 整数の全 16,384 通りと `null` を同時に区別するには 1 通り足りない。

| 表現上の条件 | `P = 16 KiB` | `P = 4 KiB` |
| --- | ---: | ---: |
| 0 も整数として数える | 14 bit | 12 bit |
| 0 を別扱いにし、非ゼロの全ワードを数える | 16,383 通り | 4,095 通り |
| 最下位 1 bit を固定して奇数だけを数える | 8,192 通り（13 bit） | 2,048 通り（11 bit） |

例えば 1 byte の全 256 通りに `null` を加えても余裕がある。2 byte、3 byte は下限の維持条件を別途示す必要がある。実アドレスの最下位ビットに印を付ける案では上位にアドレスが残り、`v < P` は導けない。

[概要](README.md) · [GC 方式の違い](gc-environments.md) · [バリアの比較](write-barriers.md) · [関数別の資料](sources.md)
