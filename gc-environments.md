# どの .NET で Segment 方式の GC が動くか

[調査概要](README.md) · [GC の各経路](sources.md) · 2026-12-12

実験的な [Satori GC](satori.md) は別実装で、.NET 11 向けに iOS ARM64 用の NativeAOT パッケージが配布されている。

**iOS ARM64 の NativeAOT を調べるなら、.NET 10 と 11 はどちらも Segment 方式を起点にできる。macOS ARM64 は .NET 11 で Region 方式に変わる。** Mac で同じ CPU と SDK を使っても、iPhone と同じ GC のコードを通るとは限らない。

## まず、使っているランタイムを区別する

.NET 10 の iOS アプリの既定は Mono。NativeAOT で発行したアプリは、共通の GC ソースを組み込んだ NativeAOT ランタイムで動く。.NET 11 ではモバイルの既定が CoreCLR に変わった。[モバイルのランタイム変更](https://learn.microsoft.com/dotnet/core/compatibility/maui/11/mobile-runtime-replacement) と [NativeAOT の位置付け](https://learn.microsoft.com/dotnet/maui/deployment/runtimes-compilation) を参照。

以下の表は **dotnet/runtime の共通 GC を組み込む場合** に、各版の `gcpriv.h` が `USE_REGIONS` を自動定義するかを比較したもの。Mono の GC、外部 GC、ビルド側からマクロを明示指定した場合は含めない。各 OS と版の組み合わせの製品サポートや動作実績を示す表でもない。

| 組み込み GC のビルド条件 | [8.0.0](https://github.com/dotnet/runtime/blob/v8.0.0/src/coreclr/gc/gcpriv.h#L146-L152) | [9.0.0](https://github.com/dotnet/runtime/blob/v9.0.0/src/coreclr/gc/gcpriv.h#L143-L149) | [10.0.14](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcpriv.h#L143-L149) | [11.0.0](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gcpriv.h#L146-L154) |
| --- | --- | --- | --- | --- |
| Windows / Linux の x64・Arm64 | Region | Region | Region | Region |
| macOS の x64・Arm64 | Segment | Segment | Segment | **Region** |
| iOS・tvOS・Mac Catalyst の 64 ビット | Segment | Segment | Segment | Segment |
| 32 ビットプロセス | Segment | Segment | Segment | Segment |
| `__sun` を定義する非 Apple の 64 ビットビルド | Region | Segment | Segment | Segment |

- .NET 10 は `__APPLE__` を一括で除外する。.NET 11 は [Apple 向けの各マクロ](https://github.com/dotnet/runtime/blob/v11.0.0/eng/native/configurecompiler.cmake#L484-L515) のうち `HOST_OSX` が立つと対象に戻す。Mac Catalyst には `HOST_MACCATALYST` が立ち、`HOST_OSX` は立たない。[GC 側のコメント](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gcpriv.h#L146-L154) は、iOS などで Region 方式が必要とする大規模な仮想アドレス予約が制約されることを理由に挙げる。
- Windows / Linux の 64 ビット環境での移行は [Microsoft の GC 設定資料](https://learn.microsoft.com/dotnet/core/runtime-config/garbage-collector) にも記載がある。32 ビットの Segment 方式では `object` 参照の幅が違うので、元の bit 63 の例をそのまま使えない。
- SunOS / illumos の例は OS 名を推測するよりも、[除外条件の背景となった issue](https://github.com/dotnet/runtime/issues/104211) と実際のコンパイル条件を照らすのが確実だ。

## 同一 OS・同一 CPU でも方式が変わる

.NET 10 の [GC のビルド定義](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/CMakeLists.txt#L106-L136) には二つの外部ライブラリがある。`BUILD_AS_STANDALONE` があるとヘッダーの自動定義は止まるが、ターゲット単位で `USE_REGIONS` を明示できる。

| 外部 GC | ソース上の区別 | 検証での意味 |
| --- | --- | --- |
| `clrgc` | Segment 方式 | 64 ビットの Windows や Linux で、Apple 以外の Segment 方式を比較する候補 |
| `clrgcexp` | x64 / Arm64 向けに `USE_REGIONS` を明示 | 同じ外部 GC の読み込み方式で Region 側を比較する候補 |

[.NET 11 の CMake](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/CMakeLists.txt#L133-L184) にもこの区別がある。比較に使う際には、対象の配布物がライブラリを含み、そのランタイムと組み合わせて使えることを確認する必要がある。

- **CoreCLR** の [起動処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/gcheaputilities.cpp#L395-L406) は `System.GC.Name` と `System.GC.Path` を参照する。両方が未指定なら組み込み GC を初期化する。[公式の Standalone GC 設定](https://learn.microsoft.com/dotnet/core/runtime-config/garbage-collector#standalone-gc) に名前とパスの違いがある。
- **NativeAOT** では [Unix](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/BuildIntegration/Microsoft.NETCore.Native.Unix.targets#L74-L78) と [Windows](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/BuildIntegration/Microsoft.NETCore.Native.Windows.targets#L22-L29) の発行ターゲットが、既定で外部 GC 選択を無効にしたライブラリを選ぶ。[無効版](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/clrgc.disabled.cpp#L13-L18) は既定 GC へ直行し、[有効版](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/clrgc.enabled.cpp#L100-L118) に環境設定を読む処理がある。`IlcStandaloneGCSupport` はこのリンク時の選択に関わる。iOS で任意の外部 GC を動かせると判断する根拠にはならない。
- **Server / Workstation** は別の選択である。[NativeAOT の発行ターゲット](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/BuildIntegration/Microsoft.NETCore.Native.Unix.targets#L37-L38) と [GC ソースの構成](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L39-L68) を参照。`GCSettings.IsServerGC` の真偽だけでは Segment / Region を判定できない。

## 実際に選ばれた方式をどう確認するか

最も直接的な手掛かりは、診断用のデータアクセス層（DAC）に GC が公開する `build_variant` だ。[ビット定義](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcinterface.dac.h#L213-L215) で `build_variant_use_region` は 1。[.NET 10 の公開処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L53738-L53755) と [.NET 11 の同じ処理](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gc.cpp#L4537-L4554) は、`USE_REGIONS` のときにこのビットを立てる。

対象の GC がこのデータを初期化し、対応するシンボルや診断手段で取得できるなら、**公開済みの値の最下位ビット**を確認する。他のビットもあるので値全体を 1 と比較しない。[初期化前の同名変数](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L146-L152) はビルド構成による別の値を持つ点にも注意する。これは内部情報で、全環境で利用できる公開 API ではない。

`System.GC.RegionRange` は補助情報になる。[.NET 10 の初期化コード](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49468-L49502) は Region 方式のときに予約範囲を計算する。ただし[設定キー自体](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gcconfig.h#L106-L109)の存在と、その分岐が実際に実行されたことは区別する。

## スタックが GC の上下限の内側に入ることがある

この仮説に最も直接関係する記述は、[NativeAOT の StompWriteBarrier](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/gcenv.ee.cpp#L374-L412) と [CoreCLR の同じ処理](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/gcenv.ee.cpp#L989-L1014) にある。新しいマネージドセグメントを追加すると、スタックや unmanaged 領域への書き込み先が、新しいヒープ上下限の内側に入り得ると明記されている。

```text
低位                                                    高位
   GC セグメント A       スタック・静的領域など       新しい GC セグメント B
   [============)        [....................)       [===============)
   |--- 旧範囲 ---|
   |----------------------- 新しい管理範囲 ---------------------------|
```

この図は配置の模式例。GC がその間の全ページを所有するわけではない。write barrier が新しい境界と古い card table を組み合わせると、旧テーブルがカバーしない範囲を参照し得る。そのためランタイムは新しいテーブルを先に公開し、必要な同期を行ってから上下限を更新する。

ここには二種類のアドレスが登場する。上のコメントが直接扱うのは **書き込み先のアドレス**。元の仮説でタグを立てるのは **書き込まれる値**。スタックが管理範囲に含まれ得る根拠は得られたが、特定の RVA データが iOS 上で実際に含まれた証拠はまだない。

## .NET 11 で変わる範囲外ルートの処理

.NET 10 の [Promote](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L50211-L50229) は範囲外なら直ちに戻る。.NET 11 の [Promote](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/interface.cpp#L1082-L1106) と [background_promote](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/background.cpp#L501-L530) は、`_DEBUG` が定義され、値が非 null で `GC_CALL_INTERIOR` がない場合、**範囲外と判定した後で Validate を呼ぶ**。[NativeAOT 用の Validate](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/gcinternal.h#L917-L945) には MethodTable を取得して検査する処理がある。対して [.NET 11 の Relocate](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/interface.cpp#L1160-L1171) の入口は範囲外で戻る。

これはアプリ側の Debug / Release の選択とは別の、ネイティブランタイムのビルド条件だ。以前の資料で扱った `HeapVerify` の設定とも別に記録したい。通常のオブジェクト参照か interior pointer かで、同じアドレスでも分岐が変わる実例になる。

.NET 10.0.14 でも、弱参照の生存判定に使う [IsPromoted2](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L49923-L49973) は `_DEBUG` のときだけ非 null の値に `Validate` を呼んでいた。範囲判定の後ではないため、弱参照の値が範囲外でも型情報を読みに行く。.NET 11 の [IsPromoted2](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/gc/interface.cpp#L806-L856) も同じ構造だ。通常のルートでは .NET 11 で追加された検査だが、weak handle には以前から存在したと分けて読む。

範囲外の値を検出した後の終了経路もランタイムで異なる。CoreCLR の [Object::ValidateInner](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/object.cpp#L528-L629) は `EX_TRY` の中から `ValidateObjectMember` を呼び、子の読み取りで起きたアクセス違反を `EX_CATCH` で捕まえる。[CHECK_AND_TEAR_DOWN](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/vm/object.cpp#L476-L483) が `EEPOLICY_HANDLE_FATAL_ERROR(COR_E_EXECUTIONENGINE)` を呼ぶため、終了コードは `0x80131506` になる。NativeAOT の [CObjectHeader::Validate](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4787-L4833) は共有 GC 側で [ValidateObjectMember を直接呼び](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L4821-L4824)、同じ捕捉を持たない。読み取り違反はそのままアクセス違反としてプロセスを終了させ、`0xC0000005` に対応する。Windows x64 の `coreclr.dll` と NativeAOT 実行ファイルでは、どちらの `ValidateObjectMember` も子の値を null 検査した後 `movq (%rcx), %rcx` で子の先頭ワードを読む。CoreCLR の `ValidateInner` はその例外を捕まえて `0x80131506` を設定し、NativeAOT の `0x80131506` 設定経路は後続の型情報検査の失敗側にある。

同じ Region 方式でも、ルート入口の [is_in_find_object_range](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/gc/gc.cpp#L8473-L8494) は、`USE_REGIONS` と `FEATURE_CONSERVATIVE_GC` が両方定義されるビルドでは上限に `bookkeeping_covered_committed` を使う。NativeAOT は [FEATURE_CONSERVATIVE_GC を定義する](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Runtime/CMakeLists.txt#L254-L256)ので、Windows x64 の NativeAOT はこの分岐を通る。Windows x64 の CoreCLR 10.0.14 の `coreclr.dll` と NativeAOT 10 の実行ファイルを逆アセンブルすると、どちらも `g_gc_lowest_address` と `bookkeeping_covered_committed` を `cmpq` と `jb`/`jae` で比較していた。iOS 向けの Segment 方式とは比較する上限が異なるが、どちらも範囲外の参照先は読まない。
