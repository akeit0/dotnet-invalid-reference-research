# C# の object に不正な参照を格納したときの .NET GC の挙動

**[Zenn 本編の原稿を読む](https://zenn.dev/akeit0/articles/dotnet-invalid-object-reference)**

`object` フィールドの中身を整数のビット列 `1` にした。Windows x64 の .NET 10.0.14 では full GC の後も `1` が残り、HeapVerify を有効にすると同じ値でプロセスが終了した。本編では Mark phase と HeapVerify で参照先を読む条件を比較し、範囲外の値を扱う条件の環境差と、8 バイトに参照と値を収める試みの結論を整理する。

ここには本編で扱った実験のコード、ログ、ランタイムのソースを追った詳しい記事を置いている。

> [!WARNING]
> 不正な参照を作る実験は未定義動作を含み、実際に子プロセスが異常終了する。結果だけを確認する場合は以下の保存済みログを参照。通常の参照を使う対照実験は別プロジェクトに分けた。

## 本編の結果を確かめる

| 読みたい内容 | 記事・コード・ログ |
| --- | --- |
| 不正な値をどこに入れると落ちたか | [Windows の実験ノート](experiments/README.md) · [CoreCLR 38 ケース](experiments/TaggedReferenceLab/results/summary.md) · [NativeAOT 38 ケース](experiments/TaggedReferenceLab/results-aot10/summary.md) |
| `1` を保存した箇所と検証の設定 | [ビット列の読み替え](experiments/TaggedReferenceLab/Bits.cs) · [通常の GC](experiments/TaggedReferenceLab/Cases.cs#L395-L406) · [HeapVerify](experiments/TaggedReferenceLab/Cases.cs#L245-L274) |
| 通常の GC と HeapVerify の分岐 | [関数別のソース調査ノート](sources.md) |
| 静的データと参照を 8 バイトに収める発想 | [タグ付き参照の仮説と制約](tagged-reference.md) · [Mac と iOS シミュレータの対照実験](experiments/Arm64Control/README.md) |

## GC の仕組みを詳しく読む

1. [ヒープ上の参照を見つける仕組みと GCDesc の実測](gcdesc.md)
   配列の型情報を読み、GC の走査ループと照合する。
2. [GCInfo とローカル変数の生存期間](gcinfo.md)
   SOS で GCInfo を読み、`GC.KeepAlive` の有無でどのレジスタが GC に報告されるかを比べる。
3. [write barrier と card table](write-barriers.md)
   Workstation と Server で card table の 1 バイトを読む。
4. [compacting GC の移動計画と pinned plug](compaction.md)
   Mark、Plan、Relocate、Compact を追い、GC が報告した移動範囲と 246 個の配列のアドレスを照合する。
5. [動かない親と移動する子](reference-storage.md)
   大きな配列や固定した配列でも子への参照は更新される。[実験結果](experiments/ReferenceLab/README.md)と Relocate phase のコードを対応させる。
6. [スタックに配置したオブジェクトの参照管理](object-stack-allocation.md)
   分岐によってスタックとヒープのどちらも指し得る変数を、JIT がどう扱うかを上流テストから読む。

## ランタイムと OS による違い

- [Segment と Region の環境差](gc-environments.md)では、OS、ランタイム、GC の実装を区別する。
- [小さい整数とヒープ下限の関係](small-values.md)では、ページサイズとアドレス範囲の判定を追う。
- [Satori GC のページ判定](satori.md)では、別の GC 実装で小さい整数や最上位ビットがどう扱われるかを調べる。

## 通常の参照を使う対照実験を手元で試す

.NET 10 SDK で次を実行する。観測値や移動の有無は環境によって変わる。[再現手順とログ](experiments/ReferenceLab/README.md)に各条件を記載した。

```sh
cd experiments/ReferenceLab
dotnet run -c Release
```

参照のビット列を読む操作は実装依存の診断実験で、保存した整数をポインタや参照に戻す処理はない。別プロジェクトの `TaggedReferenceLab` は意図的に不正な参照を作り、子プロセスが異常終了する。通常の実験には不要。

[移動先を EventPipe と照合する実験](experiments/MovementTrace/README.md)には別途 dotnet-trace を使う。

通常の参照の実験と解説は macOS ARM64 の .NET 10.0.3 を基準にした。以前のタグ付き参照の調査は主に v10.0.14 のソースと Windows x64 のログに基づく。iOS シミュレータの結果と iPhone 実機での仮説も区別している。

## ライセンス

このリポジトリのコード、ログ、調査ノートは [CC0 1.0](LICENSE)（パブリックドメイン）で公開している。引用した `dotnet/runtime` のソースコードは .NET Foundation の MIT ライセンスに従う。

