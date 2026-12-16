# タグ付き参照を C# で動かす

**実験ノート｜Windows x64 の .NET 10.0.14 CoreCLR と NativeAOT｜2026-12-13**

[Zenn 本編の原稿](https://zenn.dev/akeit0/articles/dotnet-invalid-object-reference) · [資料一覧](../README.md) · [元の仮説](../tagged-reference.md) · [通常の参照を使う実験](ReferenceLab/README.md) · [小さい値の境界](../small-values.md) · [write barrier](../write-barriers.md) · [ソース調査](../sources.md)

調査ノートはソースと仕様の照合が中心で、実行結果は限られていた。ここでは「`object` フィールドに通常の参照と bit 63 付きの静的データアドレスを同居させる」という案を実際の C# に置き換え、通常の GC 経路、weak handle、配列、HeapVerify で何が起きるかをプロセス単位で確かめた。

対象は Windows x64 の .NET 10.0.14（CoreCLR と NativeAOT）。**iOS ARM64 の実機ではない。** iOS の 16 KiB ページ、Segment の下限、ARM64 の比較命令は再現していない。したがって、以下の「通った」は「この環境のこの経路では落ちなかった」を意味し、記事の iOS 向け仮説全体の証明ではない。

ARM64 での続編は [Mac と iOS シミュレータの対照実験](Arm64Control/README.md) に分けた。タグ付き整数と通常の参照を別フィールドに置き、配列コピーと GC を比較した。

## 1. 何をコードにしたか

`Bits` はタグの付与・除去だけを行う。記事と同じく、アドレスと参照の読み替えには 2 型引数の `Unsafe.As` を使う。

```csharp
public static object? Ref(nuint bits) => Unsafe.As<nuint, object?>(ref bits);
public static nuint Value(object? reference) => Unsafe.As<object?, nuint>(ref reference);
public static nuint AddTag(nuint address) => address | Tag;
public static nuint RemoveTag(nuint tagged) => tagged & ~Tag;
```

`Tag` は `1UL << 63`。静的データ側はプロセス存続中に動かない静的フィールドのアドレスを使い、`p | T` を `object` として保存する。読み出し時は `p` に戻して先頭バイトを読む。`p` の実体はイメージ内の RVA ではなく、ロード後の静的フィールドのアドレスである。

| 実行 | ランタイム | GC | コード生成 |
| --- | --- | --- | --- |
| CoreCLR | .NET 10.0.14 | Workstation、Batch、`ConcurrentGarbageCollection=false` | JIT |
| NativeAOT 10 | .NET 10.0.14 | Workstation | AOT |

今回の [NativeAOT プロジェクト](TaggedReferenceLab/TaggedReferenceLab.Aot10.csproj)は発行時に `ServerGarbageCollection=false` を指定した。このバイナリでは `DOTNET_gcServer=1` を渡しても `GCSettings.IsServerGC=False` だった。別途、[macOS ARM64 で true を指定して再発行した実験](ReferenceLab/server.txt)では NativeAOT で Server GC が有効になった。

各ケースは子プロセスで実行し、親の実験ハーネスは終了コードと出力だけを集める。AccessViolation や `FailFast` が起きても、そのケースのプロセスだけが終了する。38 ケースを CoreCLR と NativeAOT 10 で実行した。

## 2. 通常の GC 経路は通過した

タグ付きの静的アドレスを置いた場所を変えても、full GC の前後でビット列は変わらなかった。`same=True` は、GC が値を別のアドレスに書き換えなかったことを示す。

| 置き場所 | CoreCLR 10 | NativeAOT 10 | 結果 |
| --- | --- | --- | --- |
| 静的ルート | 通過 | 通過 | `0x80007FFE...` のまま |
| スタック上の `object` ローカル | 通過 | 通過 | 同上 |
| ヒープ上のクラスのフィールド | 通過 | 通過 | 同上 |
| `object[]` の要素（`Unsafe.As` で書き込み） | 通過 | 通過 | 同上 |
| `List<object?>` の内部配列（`Unsafe.As` で書き込み） | 通過 | 通過 | 同上 |
| クラスに埋め込んだ構造体のフィールド | 通過 | 通過 | 同上 |
| 構造体配列の要素 | 通過 | 通過 | 同上 |
| ボックス化した構造体 | 通過 | 通過 | 同上 |
| `Array.Copy` でコピーした先 | 通過 | 通過 | 同上 |

対照として、同じフィールドに本物の子を置くと、full GC で子は移動し、フィールドは新しいアドレスに更新された（`moved=True`、弱参照は生存）。タグ付き値のビット列は変わらなかった。[範囲外で戻る分岐](../sources.md)と整合するが、各スロットが列挙されたか、その分岐を実行したかはログから判定できない。

[RoundTrip](TaggedReferenceLab/Cases.cs#L342-L359) はタグを付けて外し、静的フィールドから `0x5A` を読み戻した。このケースでは GC を要求していない。[HeapField](TaggedReferenceLab/Cases.cs#L384-L393) で full GC 後に確認したのはビット列の一致までで、復元したアドレスからの読み出しは別の実験だ。

## 3. 同じ値でも、処理によって意味が変わる

「通常の参照として扱われない」と一言で言っても、経路ごとに結果が違う。これは記事の「GC は同じ値を処理ごとに違う意味で扱う」という指摘を、実行結果として並べたものになる。

| 処理 | CoreCLR 10 | NativeAOT 10 | 読み |
| --- | --- | --- | --- |
| 通常のルート／ヒープ内の子の Mark・Relocate | 通過、ビット列不変 | 通過、ビット列不変 | 範囲外で戻る実装と整合 |
| `GCHandleType.Weak` | 通過、`Target` は元のタグ付き値 | 同じ | weak handle は値を消さない |
| `GCHandleType.Normal` | 通過、`Target` は元の値 | 同じ | ハンドルは残り、値も消えない |
| `new WeakReference(tagged)` | **AccessViolation**（`WeakReference.Create` の型検査） | 通過、`IsAlive=True`、`Target` は元の値 | プラットフォーム差が大きい |
| `GCHandleType.Pinned` | **AccessViolation**（`Marshal.IsPinnable`） | **FailFast** | MethodTable を読む |
| `GC.GetGeneration`（小さい値・タグ付き値） | `2147483647` | `2147483647` | 非 null の範囲外は `INT32_MAX` |
| `GC.GetGeneration(null)` | `ArgumentNullException` | `ArgumentNullException` | 公開 API の null 検査 |
| `GetType` / `GetHashCode` / `ToString` / `is string` | 異常終了（AV または内部 CLR エラー） | **FailFast** | 型情報の読み出し |
| 構造体の既定 `Equals` | 異常終了（`ValueType.Equals`） | **FailFast** | フィールドの `Equals` |
| `GC.SuppressFinalize` | 異常終了 | **FailFast**（`0xC0000005`） | MethodTable を読む |
| `ConditionalWeakTable` のキー | 異常終了（内部 CLR エラー） | **FailFast** | ハッシュ計算 |
| ファイナライザー付きオブジェクトのフィールド | 通過、ファイナライズ実行 | 同じ | フィールドの走査は通常経路 |

`GC.GetGeneration` は、`1`、`0xFF`、`0x3FFF`、`0x4000`、`0xFFFF`、`0xFFFF_FFFF`、`0x8000_0001_2345_6780`、`0xFFFF_FFFF_FFFF_FFFF` のいずれでも `2147483647` を返した。記事が `WhichGeneration` の範囲外処理として挙げていた値と一致する。一方、`null` は `ArgumentNullException` になり、`WhichGeneration` の null 分岐を公開 API からそのまま観測することはできない。

### HeapVerify では小さい値も落ちる

[検証ケース](TaggedReferenceLab/Cases.cs#L245-L274)では `DOTNET_HeapVerify=1` と `COMPlus_HeapVerify=1` の両方を設定した。full GC を要求すると、対照の本物の子は生存したまま、タグ付き値・小さい値・`object[]` のタグ付き要素がすべて異常終了した。

| フィールドの中身 | CoreCLR 10 | NativeAOT 10 |
| --- | --- | --- |
| 本物の子 | 通過、子は生存 | 通過、子は生存 |
| タグ付き静的アドレス | `0x80131506`（内部 CLR エラー） | `0xC0000005` |
| 小さい値 `1` | `0x80131506` | `0xC0000005` |
| `object[]` のタグ付き要素 | `0x80131506` | `0xC0000005` |

同じ値でも通常の GC ではプロセスが生き残り、検証を有効にすると異常終了した。[非 null の子から型情報を読む実装](../tagged-reference.md)と整合する。正確な障害命令の特定にはネイティブスタックなどの追加情報が要る。

## 4. 配列とリストは GC より手前で落ちる

`object[]` の要素へ通常の代入でタグ付き値を書くと、CoreCLR では GC の前に `CastHelpers.StelemRef` が落ちた。配列の要素型を確かめるために MethodTable を読む経路である。

```csharp
array[0] = tagged;   // CoreCLR: StelemRef で AccessViolation
```

[CoreCLR の StelemRef](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/System.Private.CoreLib/src/System/Runtime/CompilerServices/CastHelpers.cs#L440-L468) は非 null の値の MethodTable を先に読み、型が一致しなかった場合に配列自体が `object[]` かを調べる。[標準エラーを含むログ](TaggedReferenceLab/results/latest.json)の `array-store-tagged` にこのヘルパーのフレームがある。

NativeAOT 10 では同じ代入が通過し、`element_0=0x80007FF791B2C720` が残った。一方、`List<object?>.Add` は AOT でも `0xC0000409` で落ちた。型検査が省略されたかどうかは、対象コードを逆アセンブルして確認する必要がある。

別ケースでは [RawSet](TaggedReferenceLab/Cases.cs#L449-L453) で要素を整数として書いた。この操作では通常の参照代入の型検査と write barrier を通らない。両者の影響を単独で切り分ける対照にはならない。

```csharp
ref object? slot = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), index);
Unsafe.As<object?, nuint>(ref slot) = tagged;
```

この方法で値を書き込んだ配列は full GC を通過し、要素のビット列も残った。`Array.Copy` で別の `object[]` へコピーした先も通過した。コピー中にどの検査が走ったかはこの出力からは分からない。

## 5. Windows の実験では子の生存を確認した

Gen2 に昇格した親のフィールドへ、新しく作ったオブジェクトへの参照とタグ付き値を書き込み、Gen0 GC を挟んだ。

| 実行 | 新しく作ったオブジェクト | タグ付き値 |
| --- | --- | --- |
| CoreCLR 10 Workstation | Gen0 後も生存 | Gen0 後も full GC 後もビット列不変 |
| CoreCLR 10 Server | Gen0 後も生存 | 同上 |
| NativeAOT 10 | Gen0 後も生存 | 同上（Server GC ではない） |

子が生存したことは、write barrier がカードを汚し、Gen0 のカード走査がフィールドを見たことの傍証になる。この実験ではタグ付き値の書き込み時にカードが更新されたかは観測していない。別の [macOS ARM64 の実験](../write-barriers.md)では CoreCLR の非公開シンボルを使い、通常の参照の代入前後で card table を直接読んだ。 記事の ARM64 Server GC の `low=1, high=~0` の話は、この実験の範囲外である。

## 6. 14 bit の境界は再現しなかった

Windows x64 のこの環境では、マネージヒープのアドレスは TB 規模だった。以下は実行の一例で、アドレスは ASLR により毎回変わる。

| 実行 | 静的アドレス `p` | タグ付き `p \| T` | ヒープの観測範囲（ピン留め配列） |
| --- | --- | --- | --- |
| CoreCLR 10 | `0x00007FFE_B44FB0E4` | `0x80007FFE_B44FB0E4` | 約 `0x000001E8_CD402020`〜 |
| NativeAOT 10 | `0x00007FF7_91B2C720` | `0x80007FF7_91B2C720` | 約 `0x000001C5_17001848`〜 |

`1` から `0xFFFF_FFFF` までの値はすべてヒープ下限より小さく、`GC.GetGeneration` はどれも `2147483647` を返した。`0x3FFF` と `0x4000` の間に差は出ない。**iOS ARM64 の 16 KiB ページで下限が `0x4000` まで下がる条件下でなければ、14 bit と 12 bit の境界は区別できない。** この実験はその境界を支持も反証もしない。

ここで採取した配列の最小・最大アドレスは GC 内部のヒープ上下限とは異なる。bit 63 の効果を単独で示すには、タグなしの値だけが判定範囲内に入る配置と、実際の比較命令を確認したい。

## 7. 実装で踏んだ点

- **`Unsafe.BitCast<nuint, object>` は .NET 10 で `NotSupportedException` を投げる。** 記事が挙げている 2 型引数の `Unsafe.As<nuint, object?>(ref bits)` を使う必要がある。`BitCast` で書くと、GC に到達する前に例外になる。
- `GC.GetGeneration(null)` は `ArgumentNullException`。`WhichGeneration` の null 分岐を公開 API で代用できない。
- `DOTNET_HeapVerify=1` は診断モードであり、通常の実行条件ではない。今回の検証ケースでは、タグ付き値を保持したプロセスが異常終了した。
- Server GC の検証では発行設定と実行時の `GCSettings.IsServerGC` を両方記録する。
- NativeAOT の異常終了は `0xC0000409`（FailFast）や `0xC0000005`、CoreCLR は `0xC0000005` や `0x80131506` になった。終了コードだけから同じ原因と判断しない。

## 8. この実験が記事に足すもの

通常の GC 経路に関する限り、**Windows x64 の .NET 10.0.14 CoreCLR と NativeAOT で、タグ付き静的アドレスと小さい値は full GC を通過し、ビット列も変わらなかった。** これは記事の狭い仮説を、iOS 以外の環境で支える結果である。

同時に、次の三つは「GC が飛ばす」だけでは足りないことを示した。

1. **HeapVerify**は、通常時に残った小さい値 `1` でも落ちる。診断機能を有効にした瞬間に、この表現は使えなくなる。
2. **CoreCLR の配列への代入**は `StelemRef` の型検査で落ちる。GC の前に、C# の代入経路そのものが壁になる。
3. **`WeakReference` のコンストラクタ**は CoreCLR で落ちる。弱参照を扱う場合でも `GCHandle` と `WeakReference` は同じ結果にならない。

通常の GC と `GCHandleType.Weak` のケースでは値が残り、HeapVerify や `GCHandleType.Pinned` を指定したハンドルの作成ではプロセスが終了した。次に確かめたいのは、iOS ARM64 の実機での比較命令とヒープの下限だ。

## 9. 再現方法

Windows x64 用。ハーネスは `cmd.exe` で子プロセスを起動する。既存の結果を残す場合は `LAB_RESULTS_DIR` に別ディレクトリを指定する。

CoreCLR 版:

```powershell
dotnet run -c Release --project experiments/TaggedReferenceLab/TaggedReferenceLab.csproj -- harness
```

NativeAOT 10 版:

```powershell
cd experiments/TaggedReferenceLab
dotnet publish TaggedReferenceLab.Aot10.csproj -c Release -r win-x64 -o publish-aot-10
$env:LAB_RESULTS_DIR = "results-aot10"
.\publish-aot-10\TaggedReferenceLabAot10.exe harness
```

`TaggedReferenceLab/NuGet.config` は、この実験環境がオフラインだったため `experiments/nuget-feed` を指している。通常の環境では local-feed を nuget.org に置き換えて復元できる。`global.json` は SDK 10.0.403 を固定する。

生の結果:

- [CoreCLR 10.0.14 の全 38 ケース](TaggedReferenceLab/results/summary.md)
- [NativeAOT 10.0.14 の全 38 ケース](TaggedReferenceLab/results-aot10/summary.md)

コード:

- [Bits.cs](TaggedReferenceLab/Bits.cs) — タグの付与・除去と `Unsafe.As`
- [Cases.cs](TaggedReferenceLab/Cases.cs) — 38 ケースの本体
- [Harness.cs](TaggedReferenceLab/Harness.cs) — 子プロセス実行と結果集計
- [Program.cs](TaggedReferenceLab/Program.cs) — エントリポイントと共通型
