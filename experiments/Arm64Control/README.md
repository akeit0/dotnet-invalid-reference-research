# ARM64 の対照実験 ｜ 整数と参照を別々に保持する

[Windows での実験](../README.md) · [実験コード](Program.cs) · 2026-12-13

静的フィールドのアドレスに bit 63 を立てた整数と、GC が追跡する子配列を同じ構造体に入れた。これで、子が移動したときに隣の整数まで変わるかを調べられる。各要素は ARM64 で 16 バイトを使う。元の案のように 1 ワードを共用する場合の安全性は判定できない。

```csharp
private readonly record struct Slot(nuint Bits, byte[] Child);
```

## 予想と判定

1. 親配列の昇格を狙って full GC を 2 回要求してから、Gen0 のオブジェクトへの参照を含む要素を `Array.Copy` で移す。コピー元を作るメソッドを抜け、Gen0 GC と full GC を要求する。弱参照で子の生存と同一性を、先頭バイトで内容を確認する。
2. 子の先頭アドレスは観測するときだけ `fixed` で取得する。移動は必須条件にしない。保存したアドレスからメモリを読む処理はない。整数はビット列が変わらず、タグを外すと再取得した静的アドレスに戻ると予想する。
3. `object[]` として扱った `string[]` に有効な `byte[]` を代入する。型が合わないので `ArrayTypeMismatchException` を予想する。例外を捕捉できた場合を成功とする。

`PASS` は上記の生存、同一性、内容、整数の保存と復元、例外の検査に対応する。世代番号とページサイズは観測値。カードの更新や GC 内部の比較命令は観測していない。

## 観測結果

| 実行ログ | ページサイズ | コピー先の世代 | 子の世代 | 子のデータ位置 | タグ付き整数 |
| --- | ---: | ---: | --- | --- | --- |
| [macOS 27.2.1 CoreCLR 10.0.3](mac-coreclr.txt) | 16 KiB | 2 | 0 → 2 | 移動 | 不変 |
| [macOS 27.2.1 NativeAOT 10.0.3](mac-nativeaot.txt) | 16 KiB | 2 | 0 → 2 | 移動 | 不変 |
| [iOS 27.0 Simulator 10.0.12](ios-simulator.txt) | 16 KiB | 0 | 0 → 0 | 移動なし | 不変 |

全環境で子の生存と同一性を確認し、配列代入では予想した例外を捕捉した。各環境で初回と追加 5 回の計 6 回すべてが PASS となり、世代と移動の結果も環境ごとに一致した。ログには各環境の代表例を載せた。

Mac では Gen2 の配列に Gen0 のオブジェクトへの参照をコピーした条件が成立した。iOS シミュレータでは最大世代が 1 で、コピー先の世代は 0 だった。このため、iOS で古い世代が Gen0 のオブジェクトを参照する場合の挙動は未確認である。また、移動を観測しなかった理由もこのログだけでは分からない。

iOS は iPhone 17 シミュレータで、実機での NativeAOT は未測定。ログの `mono=False` は `Type.GetType("Mono.Runtime")` が型を返さなかったことだけを示す。ビルド中には `mono-aot-cross` が動いており、この型検索をランタイムの判別には使えない。iOS の出力から時刻とプロセス情報を除いた。

### 16 KiB と符号の切り分け

比較対象をページサイズに固定すると、`0x3FFF` は未満、`0x4000` は等しい。bit 63 を立てた静的アドレスは `nuint` ならページサイズより大きく、`nint` なら負になる。この比較は C# の整数演算で、GC のヒープ下限を測ったものではない。ページサイズだけから「14 bit が使える」とは結論できない。

## 再現方法

このディレクトリで実行する。SDK は 10.0.103。NuGet の取得元を空にし、インストール済みのパックとキャッシュを使った。

```sh
dotnet run -c Release
dotnet publish -c Release -r osx-arm64 -p:PublishAot=true
bin/Release/net10.0/osx-arm64/publish/Arm64Control
```

iOS 用には起動済みの ARM64 シミュレータを 1 台指定する。今回の .NET for iOS 26.5.10318 は Xcode 26.6 を要求したため、手元の Xcode 27.0 ではこのビルドに限りバージョン照合を無効化した。対応する Xcode がある場合は `-p:ValidateXcodeVersion=false` を省く。

```sh
dotnet build -c Release -p:Simulator=true -p:ValidateXcodeVersion=false
xcrun simctl install booted bin/Release/net10.0-ios/iossimulator-arm64/Arm64Control.app
xcrun simctl launch --console booted org.example.TaggedReferenceArm64Control
```
