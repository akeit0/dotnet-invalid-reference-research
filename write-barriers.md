# 参照の代入と配列コピーによる card table の更新

[概要](README.md) · [実験コード](experiments/ReferenceLab/Cards.cs) · [再現手順](experiments/ReferenceLab/README.md)

CoreCLR の write barrier は、若い世代の収集時に古い世代からの参照を探す範囲を card table に記録する。

Gen2 の配列の別々の場所に整数、null、Gen2 と Gen0 のオブジェクトへの参照を書き込み、対応する card table のバイトを前後で読んだ。

## Workstation GC と Server GC の比較

macOS ARM64、CoreCLR 10.0.3、Release、FullOpts。各モードで 6 プロセスずつ実行し、表の結果はすべて一致した。値は 16 進数。最後の行だけ、Gen0 のオブジェクトへの参照を書いた直後の場所を再利用する。

| 操作 | [Workstation](experiments/ReferenceLab/cards-0.txt) | [Server](experiments/ReferenceLab/cards-1.txt) |
| --- | --- | --- |
| Gen0 のオブジェクトへの参照と同じビット列を整数として保存 | 00 → 00 | 00 → 00 |
| 参照フィールドに null を代入 | 00 → 00 | **00 → FF** |
| Gen2 の子を代入 | 00 → 00 | **00 → FF** |
| Gen0 の子を代入 | 00 → FF | 00 → FF |
| Gen0 の子を含む 1 要素を Array.Copy | 00 → FF | 00 → FF |
| 参照が null の 1 要素を Array.Copy | **00 → FF** | 00 → FF |
| 書き込みなし | 00 → 00 | 00 → 00 |
| Gen0 の子を代入済みの場所に null を代入 | FF → FF | FF → FF |

Workstation GC では、初期値がすべてゼロの要素に対して、`Child` に null を代入しても、既定値の構造体で上書きしても、結果は同じ全ゼロだ。card table の値はそれぞれ 00 と FF だった。印は次回の走査候補を表す。現在の参照関係を正確に写したものではない。

## card table の読み取り位置

[GCDesc を測ったときの Entry](gcdesc.md) を固定配列に並べ、128 要素おきに書き込む。1 要素 16 バイトなので間隔は 2,048 バイトだ。この環境の [ARM64 のカード更新処理](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/arm64/patchedcode.S#L316-L327) は次の計算を行う。

```text
調べるバイトのアドレス = g_card_table の値 + (書き込み先アドレス >> 11)
```

右に 11 ビットずらすと、同じ 2,048 バイト区間内の書き込みは同じバイトに対応する。そこで配列の両端に余白を取り、隣り合う 7 バイトを比較した。整数フィールドは参照の 8 バイト後ろにある。今回の先頭位置は両ログとも区間の先頭から 32 バイトで、両フィールドは同じ区間に収まる。

[Cards.cs](experiments/ReferenceLab/Cards.cs) は `nm` でインストール済みの `libcoreclr.dylib` のシンボルを調べる。公開関数 `coreclr_initialize` から非公開変数 `g_card_table` までの差をロード後の関数アドレスに足し、変数に入っている値を読む。内部テーブルには一切書き込まない。計測中は `TryStartNoGCRegion` を使い、両ログとも収集回数の差は 0 だった。

## 単一代入と一括コピーの実装

[実際の ARM64 の逆アセンブル](experiments/ReferenceLab/cards-arm64.txt)で同じ配列への二つの代入を比べる。整数の代入は `str x2, [x0, #0x08]`。参照の代入は書き込み先を X14、値を X15 に入れて `CORINFO_HELP_ASSIGN_REF` を呼ぶ。null も同じ `Store` の引数として渡した。定数の null を直接代入する式に対する最適化はこの比較に含まれない。

- **単一の参照代入**では、[PreGrow64 と PostGrow64](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/arm64/patchedcode.S#L356-L387) に[格納する値の範囲を調べる処理](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/arm64/patchedcode.S#L260-L276)がある。一方、[SVR64](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/arm64/patchedcode.S#L393-L408) はこの比較を省く。Server で null や Gen2 のオブジェクトへの参照でも印が付いたことと整合する。
- **配列のコピー**では、[Array.Copy](https://github.com/dotnet/runtime/blob/v10.0.3/src/libraries/System.Private.CoreLib/src/System/Array.cs#L399-L421) が要素型に参照が含まれるかを調べる。`Entry[]` なら [BulkMoveWithWriteBarrier](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/comutilnative.cpp#L557-L565) に進む。[一括コピー用のカード更新](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/gchelpers.inl#L57-L81) はコピー先と長さから範囲を求め、各バイトを FF にする。コピーした要素に実際に子が入っていたかはここでは調べない。

測ったのは操作前後のバイト値だ。どのバリア本体をランタイムが選んだか、FF のままの場所に再度ストアしたか、次の GC でどこまで走査したかは記録していない。

## タグ付き参照の範囲判定

ここからは主に .NET 10.0.14 の NativeAOT のソース調査。上の実験では有効な参照と null だけを参照フィールドに書いた。bit 63 付きの不正な参照については、別途、対象の実装がどの条件を検査するかを追う。

[Satori GC の ARM64 バリア](satori.md) はページ番号を使い、書き込み先と格納する値で上位ビットの扱いが異なる。

**Segment 方式の Server GC には、ARM64 の符号なし比較をそのまま通ってカード更新側へ進む例がある。** 命令列を読むだけでは見落とすのが、比較に使われる上限だ。

### ARM64 NativeAOT で、同じ値を比較する

ヒープ上のフィールドに `v = 0x8000_0001_2345_6780` を書き込むと仮定する。対象は [RhpAssignRefArm64](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L265-L275) による参照の代入。書き込み後、[カードの判定](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L124-L144) は符号なしで `low ≤ v < high` のときだけ更新側へ進む。

| Segment 方式で使うバリアの境界 | low | high | この例の結果 |
| --- | --- | --- | --- |
| Workstation の例（境界は仮の値） | `0x0000_0002_0000_0000` | `0x0000_0003_0000_0000` | 上限以上なので飛ばす |
| Server の初期化値（64 ビット） | `0x0000_0000_0000_0001` | `0xFFFF_FFFF_FFFF_FFFF` | **区間内なのでカードを調べる** |

根拠を呼び出し順に追う。

1. [gcimpl.h](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcimpl.h#L5-L13) で Server GC 向けに `MULTIPLE_HEAPS` が定義される。
2. [GC 初期化](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L15542-L15559) では、Region、Segment の複数ヒープ、Segment の単一ヒープに分岐する。複数ヒープの分岐は共通バリアに `1` と `~0` を渡す。各ヒープ内部の世代境界は別に持つ。
3. [stomp_write_barrier_initialize](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L2197-L2217) から [NativeAOT の初期化処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/gcenv.ee.cpp#L429-L457) に渡り、`g_ephemeral_low` と `g_ephemeral_high` に入る。[Segment の世代境界を後から調整する関数](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L14332-L14345) でも、バリアへ実境界を通知するのは `MULTIPLE_HEAPS` がない場合だ。
4. [.NET 11.0.0 の初期化](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gc.cpp#L3622-L3639) と [ARM64 の比較](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/runtime/arm64/WriteBarriers.S#L125-L144) にも同じ組み合わせが残る。

この結論は上記のコードが選ばれた場合のもの。特定の iOS アプリが Server GC を使うことや、既に汚れたカードへ再度書き込みが発生することまでは意味しない。

### 書き込み先と、書き込む値を分ける

`holder.Value = v` には、フィールドのアドレス `&holder.Value` と中身 `v` がある。

| 判定するもの | ARM64 のレジスタ | 何を判定するか |
| --- | --- | --- |
| 書き込み先 | `x14` | [Checked バリア](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L228-L251) が `g_lowest_address` ～ `g_highest_address` と比較。範囲外ならストアだけで戻る。 |
| 書き込む値 | `x15` | [ストア後のマクロ](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/arm64/WriteBarriers.S#L106-L144) が ephemeral の上下限と比較。範囲内なら書き込み先側のカードを調べる。 |

この Checked は **宛先がヒープにあり得るかを調べるバリア**を意味する。ランタイムの Checked ビルドや、値が正しいオブジェクトかの検査とは別の用語だ。値に付けたタグは宛先の判定に影響しない。

### Windows x64 CoreCLR の比較例

[WriteBarrierManager](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/writebarriermanager.cpp#L388-L423) は Region 用情報、Server GC の選択、上限検査が必要になったかどうかで実装を切り替える。以下は通常版の代表例。

| バリア | 値についての検査 | bit 63 が立った例 |
| --- | --- | --- |
| [PreGrow64](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/amd64/JitHelpers_FastWriteBarriers.asm#L43-L65) | 下限のみ | 下限未満でないのでカードを調べる |
| [PostGrow64](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/amd64/JitHelpers_FastWriteBarriers.asm#L105-L123) | 下限と上限 | 実上限以上なら戻る |
| [SVR64](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/amd64/JitHelpers_FastWriteBarriers.asm#L155-L181) | 値の境界検査を省略 | カードを調べる |
| [Byte Region64](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/amd64/JitHelpers_FastWriteBarriers.asm#L209-L240) | 宛先世代を見て、必要なら値の上下限を比較 | 実上限以上なら値側の世代マップを引く前に戻る |

write barrier が更新するのは、書き込み先に対応する card table のエントリだ。後の [カード走査](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L42136-L42198) は子の値を改めて収集範囲と比較する。反対に、参照の代入で更新を飛ばしても、[配列の一括コピー](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/GCMemoryHelpers.inl#L288-L318)や近隣のフィールドへの書き込みによって同じカードは汚れ得る。
