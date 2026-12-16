# GCInfo とローカル変数の生存期間

[概要](README.md) · [ヒープ上の参照位置](gcdesc.md) · [実験コードと手順](experiments/ReferenceLab/README.md)

同一メソッド内で `GC.KeepAlive` の有無による配列の生存期間の違いを調べた。弱参照を作ってから full GC を要求し、直後に対象を取得できるか調べた。

```csharp
var child = new byte[128];
var weak = new WeakReference<byte[]>(child);
Collect(GC.MaxGeneration);
bool alive = weak.TryGetTarget(out _);
GC.KeepAlive(child);  // この行がある版とない版を別メソッドにする
return alive;
```

## Release ビルドでの生存結果

| macOS ARM64 / .NET 10.0.3 | KeepAlive なし | KeepAlive あり |
| --- | --- | --- |
| [CoreCLR、Tier 0](experiments/ReferenceLab/quickjit.txt) | 取得できた | 取得できた |
| [CoreCLR、FullOpts](experiments/ReferenceLab/coreclr.txt) | **取得できなかった** | 取得できた |
| [NativeAOT、Workstation](experiments/ReferenceLab/nativeaot.txt) | **取得できなかった** | 取得できた |
| [NativeAOT、Server](experiments/ReferenceLab/server.txt) | **取得できなかった** | 取得できた |

弱参照を作った後、`child` を使う予定がなければ、GC の時点で強い参照がもうなくてもよい。逆に、その時点まで必ず生存させたいなら [GC.KeepAlive](https://learn.microsoft.com/dotnet/api/system.gc.keepalive?view=net-10.0) を必要な処理の後に置く。アドレスを固定する効果はない。なしの版で生存してもテスト失敗にはしていない。

今回の比較では分岐を一つのメソッドにまとめると、GC の後で `child` を使う経路が残る。そこで [LocalLastUse と LocalKeepAlive](experiments/ReferenceLab/Program.cs) に分け、両方に `NoInlining` を指定した。Tier 0 と FullOpts はそれぞれ別プロセスでの初回呼び出しで、同じメソッドの昇格を追った実験ではない。

## FullOpts の GCInfo に記録されたレジスタ

[FullOpts の GCInfo と逆アセンブル](experiments/ReferenceLab/gcinfo-full.txt)は同じプロセスから採取した。二つのメソッドを実行してからダンプを取り、SOS の `name2ee` で各メソッドの JIT コードの先頭を調べ、`gcinfo` で参照位置の表を読み出した。収集中のレジスタ値を保存したわけではない。実行後にも残る、**その命令位置で何を参照として報告するかの記録**を読んでいる。

まず、逆アセンブルで配列を作る `CORINFO_HELP_NEWARR_1_VC` の直後を見る。戻り値を `mov x19, x0` で保存している。続く `CORINFO_HELP_NEWFAST` で作る弱参照の方は `mov x20, x0` だ。ここで X19 は子の配列、X20 は弱参照オブジェクトと対応づけられる。

次に両メソッドの `G_M000_IG06` を見る。先頭はメソッド内のオフセット `0x68` で、ARM64 の命令は 4 バイトずつ進む。次は途中を省いたものだ。

```text
+0x68  bl   System.GC:GetMaxGeneration():int
+0x6C  movz x1, ...         ← GetMaxGeneration からの復帰位置
       ...
+0x78  ldr  x1, [x1]
+0x7C  blr  x1              ← Collect への間接呼び出し
+0x80  ldr  x0, [x20,#8]   ← 復帰して弱参照のハンドルを読む
```

`Collect` はインライン化を抑止した自前のメソッドだ。間接呼び出しの対応は、最大世代を取得してから弱参照を読むまでの C# と命令列を照合した。呼び出し元の復帰位置 `0x80` で、SOS の出力を比べる。

| 位置 | LocalLastUse | LocalKeepAlive |
| --- | --- | --- |
| `0x44` weak handle の生成直後 | `+X20 +X19` | `+X20 +X19` |
| `0x6C` 最大世代の取得直後 | `+X20` | `+X20 +X19` |
| `0x80` Collect の復帰位置 | `+X20` | `+X20 +X19` |

`0x6C` の時点で、`KeepAlive` なしの版では、弱参照を後で読むための X20 だけが残る。レジスタ X19 に古いビット列が残っていたとしても、ここで GC に報告する参照に X19 は含まれない。`KeepAlive` ありの版では X19 も報告される。これが冒頭の生存結果と一致する。

## Tier 0 の Untracked スロット

[Tier 0 の出力](experiments/ReferenceLab/gcinfo-tier0.txt)には両方のメソッドに同じ行がある。

```text
Untracked: +Fp+28 +Fp+20 +Fp+18
```

ここでの Untracked は命令位置ごとに生死の切り替えを記録しないスロットを指す。通常のフレームの列挙では[デコーダーがまとめて報告する](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/gcinfodecoder.cpp#L1094-L1106)。[ReportUntrackedSlots](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/gcinfodecoder.cpp#L1146-L1165) は対象のスロットを順に GC に渡す。

配列の生成直後にある `str x0` の保存先は、なしの版では `[fp, #0x18]`、ありの版では `[fp, #0x28]`。位置は違っても、どちらも上の一覧に含まれる。なしの版でも収集前にそのスロットをクリアする命令がなく、子の参照が残る。この挙動に依存して生存期間を決めることはできない。

## GCInfo の生成とデコード

CoreCLR v10.0.3 の ARM64 では次の順に読める。

1. [JIT の gcencode.cpp](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/jit/gcencode.cpp#L4715-L4739) でレジスタの位置と状態変化を記録する。[スタック上の変数](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/jit/gcencode.cpp#L4805-L4840)には生存の開始と終了を記録する。オブジェクト内部を指し得る byref には `GC_SLOT_INTERIOR` を使う。
2. [EECodeManager::EnumGcRefs](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/eetwain.cpp#L1326-L1353) はメソッド内の現在位置 `curOffs` と GCInfo をデコーダーに渡し、`EnumerateLiveSlots` を呼ぶ。
3. デコーダーは [ARM64 のレジスタ](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/gcinfodecoder.cpp#L1802-L1853)や[スタック上の位置](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/gcinfodecoder.cpp#L2292-L2334)を GC に報告する。

## 配列の移動に伴う `ref` の更新

同じ実験の `Interior` は `ref data[50]` を受け取り、full GC の前後に要素のアドレスを採取してから、その `ref` 経由で 123 を書き込む。`fixed` は採取用メソッドの中だけで使い、GC をまたいで固定しない。

[CoreCLR のログ](experiments/ReferenceLab/coreclr.txt)では `0x700000FBD2 → 0x700000FA92` と位置が変わり、呼び出し元で `data[50] == 123` を確認できた。配列の先頭からの位置関係は保たれた。呼び出し元も配列を使うので、この実験が確認するのは移動後の書き込み先であり、`ref` 単独での生存ではない。
