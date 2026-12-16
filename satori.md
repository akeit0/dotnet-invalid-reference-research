# Satori GC では小さい整数と bit 63 をどう判定するか

[概要](README.md) · [標準の Segment GC の下限](small-values.md) · 2026-12-12

**Satori では、上位をゼロにした 1〜3 byte の整数はすべて未使用のページ番号 0 に入る。** 調べた版のヒープ所属判定だけを見れば下位 30 bit がこの区画に収まる。さらに、先頭 4 GiB が保護された iOS ARM64 プロセスであれば、下位 32 bit 全域が Satori の管理ページから外れる。これは数値の分類であり、任意の値を `object` に格納する契約はない。

一方、**ARM64 では bit 63 を立てても `IsInHeap` の結果が変わらない**。もとのアドレスがどのページに属するかで決まる。小さい整数と高位タグで結果が分かれる理由を、以下で追う。

## 1. どのランタイムを調べたか

[VSadov/Satori の 2026-12-11 のコミット](https://github.com/VSadov/Satori/commit/a6bf0abb2350b1bfbec0bb354e9751fe753176e9) を基準にした。標準の .NET に含まれる Segment / Region の切替とは独立した実験的な GC。フォークの NativeAOT は [従来の WKS・SVR のビルドを外し](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L1-L11)、[Satori のファイル群](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L79-L97) を組み込み、[`FEATURE_SATORI_GC` と `FEATURE_SATORI_EXTERNAL_OBJECTS`](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L355-L358) を有効にしている。通常の iOS NativeAOT については [環境別の比較](gc-environments.md) を参照。

iOS 対応には資料間で記述の差がある。

- [GC ディレクトリの README](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/README.md#L40-L45) の対応表は Windows、Linux、macOS まで。[Apple モバイル向けの変更 #118](https://github.com/VSadov/Satori/pull/118) は 2026-10-15 に取り込まれ、投稿者はシミュレーターと ARM64 実機での動作を報告している。小さい整数を格納する実験の報告ではない。
- 実際に取得した MSBuild SDK の README では [PublishWithSatoriGC 11.0.2-satori.48733477142.1](https://www.nuget.org/packages/PublishWithSatoriGC/11.0.2-satori.48733477142.1) に `net11.0-ios` の NativeAOT 例があり、[ios-arm64 用 AotSdk](https://www.nuget.org/packages/PublishWithSatoriGC.AotSdk.ios-arm64/11.0.2-satori.48733477142.1) もある。[10.0.17-satori.48733476727.1](https://www.nuget.org/packages/PublishWithSatoriGC/10.0.17-satori.48733476727.1) の対応一覧に iOS はない。
- [11 系のビルド実行](https://github.com/hez2010/Satori/actions/runs/48733477142) の [ソース](https://github.com/hez2010/Satori/tree/27e23c0b7b15b56f056756b1c49aec4d38e52ea0/src/coreclr/gc/satori) も照合した。下記のページ定数、`SatoriHeap.h/.cpp`、`SatoriObject.inl`、`SatoriRecycler.cpp`、Unix の予約処理、ARM64 の write barrier は基準コミットとバイト単位で一致した。`SatoriGC.cpp/.h` には差がある。配布バイナリの逆アセンブルや実機検証は行っていない。

## 2. 1 GiB ごとに所属を記録する

[共通定数](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/inc/satoriconstants.h#L7-L15) と [領域の粒度](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriUtil.h#L56-L64) を組み合わせると、仮想アドレス 48 bit を 1 GiB ごとに分割し、[各区画に 1 byte](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.h#L293-L298) を割り当てる。全体で 2¹⁸ エントリ、256 KiB。各区画を指すポインターの表も別に持つ。Satori の「ページ」は 1 GiB の倍数、リージョンの粒度は 2 MiB、iOS の仮想メモリのページは典型的に 16 KiB と、役割ごとに単位が異なる。

```text
ARM64 の IsInHeap が読むアドレスの位置
 63             48 47                 30 29                      0
+-----------------+---------------------+-------------------------+
| 判定には使わない | ページ番号 18 bit   | 区画内の位置 30 bit      |
+-----------------+---------------------+-------------------------+
```

[`IsExternal`](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriObject.inl#L81-L89) は [`Start()` が返す自身のアドレス](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriObject.inl#L66-L69) に対する [`IsInHeap`](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.h#L110-L120) の否定。ARM64 のページ番号は `(v >> 30) & 0x3_FFFF`。この式は表の添字を示す。関数の先頭にポインターサイズの整列を要求する assert があり、64 bit の検証有効時には `1` や `0xFF` はここで条件を満たさない。

| ワード全体の値 | ページ番号 | 数値から分かること |
| --- | ---: | --- |
| `0x01`、`0xFFFF`、`0xFF_FFFF` | 0 | すべて先頭区画。いずれも 8 byte 整列は満たさない |
| `0x3FFF_FFF8` | 0 | 先頭区画の最大の 8 byte 整列値 |
| `0x4000_0000` | 1 | 一般の環境ではここから予約候補になり得る |
| `0xFFFF_FFF8` | 3 | 先頭 4 GiB が保護された環境では管理外 |
| `0x1_0000_0000` | 4 | 4 GiB の境界。実際に管理されるかは予約結果による |

**30 bit の根拠**は [`SatoriHeap::Create`](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.cpp#L98-L123) が最初の候補を最低 1 にすること。[通常ページ](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.cpp#L162-L181) は候補以上を探し、[予約成功後に表を更新して次の候補を進める](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.cpp#L186-L211)。[大きなページ](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.cpp#L237-L263) も同じ候補以上から始め、[占有する区画だけを表に記録する](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.cpp#L285-L305)。0 番を登録する経路はこの二つにはない。

**iOS で 32 bit まで広がる根拠**は [Apple 向けの `GetUserAddressRange`](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/unix/gcenv.unix.cpp#L1158-L1181)。`task_info(TASK_VM_INFO)` から最小・最大アドレスを読み、最小を 1 GiB 境界に切り上げる。最小が 4 GiB なら先頭候補は 4。取得できない場合は候補 1 から始めるが、[指定アドレスで予約を要求し](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriPage.cpp#L52-L65)、[違う場所が返れば解放して失敗とする](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/unix/gcenv.unix.cpp#L485-L527)。[XNU の 4 GiB 保護](https://github.com/apple-oss-distributions/xnu/blob/f6217f891ac0bb64f3d375211650a4c1ff8ca1ea/bsd/kern/mach_loader.c#L896-L904) が効く限り、番号 1〜3 で予約は成立しない。

標準の Segment GC は表を広げるときに実際の予約の間の隙間も比較範囲に含める。Satori の表で離れた 2 ページに印を付けても、その間の未予約の区画は 0 のまま。逆に、登録済みの区画内では、[カード表などの管理領域](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriPage.cpp#L67-L80) も同じページ番号を持つ。所属判定だけではオブジェクト先頭であることまでは分からない。

## 3. ルート、ヒープ内の子、スレッドローカル GC

[設計の概要](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/README.md#L19-L32) では世代別・並行・移動を伴う GC に加え、Gen 0 については他のスレッドを止めずに回収する経路がある。小さい値が処理対象から外れる理由はそれぞれ異なる。

以下の表では `v = 0xFF_FFF8` を例に取る。上位ゼロで 8 byte に整列した 24 bit の値なので、整列の assert とページ所属の判定を分けて読める。`FEATURE_SATORI_EXTERNAL_OBJECTS` が有効な構成を想定する。

| 経路 | どの段階で対象から外れるか |
| --- | --- |
| 通常ルートの [MarkFn](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRecycler.cpp#L2714-L2767)・[MarkFnConcurrent](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRecycler.cpp#L2874-L2894) | 非 null の通常参照は `IsExternal()` が真なので、所属リージョンの世代を読む前に戻る。 |
| 通常ルートの [UpdateFn](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRecycler.cpp#L2772-L2817) | `IsRelocatedTo` は [既定で `notExternal = false`](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriObject.h#L82-L86)。[外部なら移動なし](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriObject.inl#L245-L269) と返し、スロットを書き換えない。 |
| スタックも指せる interior pointer | [RegionForAddressChecked](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.cpp#L315-L324) から [PageForAddressChecked](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.h#L99-L108) を使う。番号 0 のページポインターが空なので `FindObject` に進まない。通常参照と判定手順が違う。 |
| ヒープ内の子の [通常マーク](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRecycler.cpp#L3675-L3687)・[並行マーク](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRecycler.cpp#L3389-L3403) | `child && !child->IsExternal()` の条件に入らず、子をマーク対象に加えない。 |
| ヒープ内の子の [参照更新](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.cpp#L3538-L3563)・[昇格時の更新](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.inl#L1468-L1489) | 前者は `IsRelocated()` 内で外部を除外。後者は呼び出し側で外部を除外してから `IsRelocated<true>()` を使う。 |
| スレッドローカル GC の [MarkFn](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.cpp#L1187-L1208)・[UpdateFn](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.cpp#L2314-L2336) | ルート値がそのスレッドの対象リージョンの `[FirstObject(), End())` に入るかを直接確認する。 |
| スレッドローカル GC の [子のマーク](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.cpp#L1818-L1830)・[移動後の更新](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.cpp#L2515-L2533) | [SameRegion](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriObject.inl#L101-L104) は XOR で上位部分が一致するかを判定する。先頭区画には対象リージョンがないため一致しない。 |

### スタック割り当てとの関係

[Object Stack Allocation](object-stack-allocation.md) はコンパイラがオブジェクトをスタックへ配置する最適化。Satori のスレッドローカル GC は **ヒープにあるスレッド専用の領域を、他のスレッドから参照されていない間に回収できる** 仕組み。例えば [ハンドルを作る際](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriObject.cpp#L45-L60) は、自スレッドで追跡中のオブジェクトを外部からも到達可能になったものとして再帰的に記録する。ここでいう escape と、ページ表で `IsExternal()` が真になることも別の概念になる。

スタックからヒープへ参照を含む範囲を一括コピーするときは、[コピー元にある各ワードの型が分からない](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.cpp#L1445-L1459) 場合がある。Satori は [現在のリージョン内か、実際のオブジェクト先頭かなどを確認](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRegion.cpp#L1473-L1492) してから escape を記録する。この検査は通常の `object` フィールドを走査するたびに行われるものではない。

### 外部オブジェクトとして扱う効果

- [WhichGeneration](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriGC.cpp#L190-L200) は `2147483647` を返す。[IsPromoted](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriGC.cpp#L359-L373) は真を返す。外部のオブジェクトを今回の回収で死んだと見なさない。
- [RegisterFrozenSegment と IsInFrozenSegment](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriGC.cpp#L723-L754) を合わせて読むと、外部対応時の登録は成功を示す値を返し、判定は外部なら真、内部なら世代 3 かを調べる。外部と判定された値について Frozen Object の正しいレイアウトを確認したことにはならない。
- [並行時の依存ハンドル](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriRecycler.cpp#L5126-L5168) では外部の主対象はマーク済みかを検査せずに副対象へ進み、副対象そのものが外部なら戻る。外部をすべて無視するという説明ではこの違いが消える。
- [ファイナライズ登録](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriGC.cpp#L289-L298) の assert は、外部かどうかの検査より先に型情報を使う。[インクリメンタルな移動の検証](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriIncrementalRelocation.cpp#L1312-L1327) は先に外部を除外する。検証処理でもどの関数を通るかが重要になる。

## 4. ARM64 の write barrier と bit 63

[バリア初期化](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.cpp#L43-L58) で `lowest_address = 1` とあるが、ここではダミー値。`card_table` にページポインターの表、`card_bundle_table` に所属を表すバイトの表を渡す。[NativeAOT の受け取り側](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/nativeaot/Runtime/gcenv.ee.cpp#L488-L499) と [メモリ操作ヘルパー](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/nativeaot/Runtime/GCMemoryHelpers.inl#L36-L55) にも対応関係がある。[ビルドに含まれるアセンブリ](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L321-L332) を、何を判定しているかで分けて読む。

| 判定対象 | ARM64 の処理 | bit 63 が立っていたら |
| --- | --- | --- |
| [通常参照のヒープ所属](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.h#L110-L120) | bit 30〜47 を抽出する | 元のアドレスと同じ判定 |
| [interior pointer のページ検索](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriHeap.h#L99-L108) | 30 bit 右シフト後に表の有効長と比較する | 有効長の範囲外としてページなし |
| [参照の代入の書き込み先](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/runtime/arm64/WriteBarriers.S#L416-L433) | `ubfx` で bit 30〜47 を抽出する | 所属判定に影響しない。格納先アドレスそのものは保持する |
| [ヒープへ格納する参照値](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/runtime/arm64/WriteBarriers.S#L440-L467) | 30 bit 右シフトした値をそのまま添字に使う | タグなしの管理参照という前提を満たさない。外部扱いで戻るとはいえない |

書き込み先はネイティブのメモリを指すこともあるが、格納する値には通常の管理参照が期待される。[CompareExchange](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/runtime/arm64/WriteBarriers.S#L664-L681) と [Exchange](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/runtime/arm64/WriteBarriers.S#L873-L890) にもこの区別がある。CPU がデータアクセス時に最上位バイトを無視する環境でも、シフトによる添字計算の意味は変わらない。

一方、上位ゼロの小さい値は格納値側でも添字 0 になる。所属表が 0 なので [外部・null 用の格納処理](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/runtime/arm64/WriteBarriers.S#L490-L498) に進み、参照の代入ではカードを更新しない。[一括コピー](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/nativeaot/Runtime/GCMemoryHelpers.cpp#L46-L67) はまずコピー先で分岐し、ヒープへのコピーでは [ローカルな代入か、カードが必要な時期かを判断](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriGC.cpp#L909-L937) して [範囲単位で更新](https://github.com/VSadov/Satori/blob/a6bf0abb2350b1bfbec0bb354e9751fe753176e9/src/coreclr/gc/satori/SatoriGC.cpp#L874-L889) する。各要素が小さいかどうかだけでは一括コピーの結果は決まらない。

### 元の RVA 案に戻るとどうなるか

既にロードされたイメージ内の静的データは、存続中はその仮想アドレスを占有する。Satori が同じ 1 GiB 区画全体を新たに予約することはできない。したがって **通常のイメージにある生の RVA データのアドレスは、タグを付ける前から管理ページ外と判定される** と推論できる。前提はロード後の実アドレスで、ヒープへコピー済みのデータや、イメージ先頭からの相対オフセットとは区別する。

この性質は `IsInHeap` だけで静的データと正しい Frozen Object を識別できないことも意味する。bit 63 を追加してもページ所属は変わらず、格納値側のバリアの前提からも外れる。`object` として型情報や等価性を扱う問題は [共通の調査ノート](sources.md) に残る。

## 5. 数値だけで比較した結論

| 対象 | 上位ゼロで全域が管理外になる幅 | 根拠 |
| --- | ---: | --- |
| [標準 .NET 10.0.14 Segment GC](small-values.md)、16 KiB、下方拡張あり | 14 bit | 管理用テーブルの比較下限が 1 OS ページまで下がり得る |
| 今回の Satori、OS の低アドレス保護を仮定しない場合 | 30 bit | 番号 0 の 1 GiB を使わない |
| 今回の Satori、先頭 4 GiB 保護ありの iOS ARM64 | 32 bit | 番号 0〜3 にページを確保できない |

この表は **ワード全体の数値範囲** を比較する。8 byte 整列という条件も課せば、下位 30 bit の範囲で 2²⁷ 通り、32 bit の範囲で 2²⁹ 通り。`null` を別にすれば各 1 通り減る。生の奇数も含めた 24 bit 整数の全パターンが整列条件を満たすわけではない。

補足として [10 系ビルド](https://github.com/hez2010/Satori/actions/runs/48733476727) の [ページ探索](https://github.com/hez2010/Satori/blob/4fc4854c4e322ead0817c41924f22e2d8d626bab/src/coreclr/gc/satori/SatoriHeap.cpp#L108-L123)、[所属判定](https://github.com/hez2010/Satori/blob/4fc4854c4e322ead0817c41924f22e2d8d626bab/src/coreclr/gc/satori/SatoriHeap.h#L110-L120)、[ARM64 の格納値判定](https://github.com/hez2010/Satori/blob/4fc4854c4e322ead0817c41924f22e2d8d626bab/src/coreclr/runtime/arm64/WriteBarriers.S#L497-L505) でも同じ要点を確認した。これを 10 系の iOS 対応の根拠には使っていない。

[概要](README.md) · [標準 GC の下限](small-values.md) · [標準 GC のバリア](write-barriers.md) · [スタック割り当て](object-stack-allocation.md)
