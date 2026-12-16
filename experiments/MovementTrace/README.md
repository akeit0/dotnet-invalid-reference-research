# GC が報告した移動先と C# で読んだアドレスを照合する

[実験本体](../ReferenceLab/Movement.cs) · [照合コード](Program.cs) · [代表ログ](results.txt) · [解説](../../compaction.md)

macOS ARM64、SDK 10.0.103、CoreCLR 10.0.3、Workstation、`ConcurrentGarbageCollection=false`、Release、Tiered Compilation 無効。計測対象に解析用ライブラリが入らないよう、TraceEvent 3.2.4 は別プロセスで使う。

## 再現方法

このディレクトリで実行する。初回は NuGet からツールと解析用パッケージを取得する。すでに [dotnet-trace](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-trace) が PATH にあれば `./run.sh` だけでもよい。

```sh
tools=$(mktemp -d)
dotnet tool install dotnet-trace --version 10.0.745401 --tool-path "$tools"
DOTNET_TRACE="$tools/dotnet-trace" ./run.sh
```

[run.sh](run.sh) は各条件を別プロセスで実行し、標準出力と EventPipe の記録を組にして解析する。トレースは終了時に削除する。プロバイダーの `0x400001` は [GC と GCHeapSurvivalAndMovement のキーワード](https://github.com/dotnet/runtime/blob/v10.0.3/src/coreclr/vm/ClrEtwAll.man#L16-L60) を合わせた値。イベントのレベルは Informational。

## 条件と判定

`byte[1000]` を 18 個作り、添字 0、5、6、13 の参照を外す。生成メソッドを抜けてから、次の条件で `GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: true)` を呼び出す。

| 引数 | 追加条件 | 保持する配列数 |
| --- | --- | ---: |
| `--move` | なし | 14 |
| `--pin` | 9 番だけ GCHandle で固定 | 14 |
| `--pin-gap` | 9 番を固定し、10 番を解放候補にする | 13 |

- `old` と `new` は [Snapshot](../ReferenceLab/Program.cs) で採取したオブジェクト参照のビット列。実装依存の読み取りで、保存した数値の逆参照は行わない。参照を外した箇所の `new=0` は観測対象外の印。5 番だけ別途弱参照の消失も確認する。
- 前後の収集回数差が 1 であること、`GC.GetGCMemoryInfo()` の `Generation` と `Compacted`を確認する。解析側ではその GC 番号に対応する開始・終了イベントの間だけを使う。前処理の full GC の範囲は含めない。
- 保持した配列ごとに旧アドレスを含む範囲が一つだけあり、範囲内の位置を移動先に足した値が実測値と一致することを確認する。参照を外した配列の旧アドレスは対象範囲に含まれないことも検査する。C# 側では配列の先頭と末尾の値、固定対象の位置も確認する。
- `PASS` はこの照合の成功を表す。固定していない 10 番が動くか、イベントの件数や長さが代表例と一致するかは成功条件に含めない。割り当て順と物理的な隣接は別なので、ログの `old` の差も確認する。

各条件 6 回、計 18 プロセスで 246 件の生存配列を照合した。代表ログは各条件の初回分。対照として 9 番の移動後アドレスを変更したログを与えると、解析側は不一致を検出し終了コード 1 を返した。
