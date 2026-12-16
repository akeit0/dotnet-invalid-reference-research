using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TaggedReferenceLab;

internal static class CaseCatalog
{
    public static readonly nuint SyntheticTagged = unchecked((nuint)0x8000_0001_2345_6780);

    private static readonly nuint[] SmallValues =
    [
        1,
        0xFF,
        0xFFF,
        0x3FFF,
        0x4000,
        0xFFFF,
        0x1_0000,
        0xFF_FFFF,
        0x100_0000,
        0xFFFF_FFFF,
    ];

    private static nuint TaggedStatic => Bits.AddTag(StaticData.ProbeAddress);

    public static Dictionary<string, CaseSpec> Create()
    {
        var cases = new Dictionary<string, CaseSpec>(StringComparer.OrdinalIgnoreCase);

        void Add(CaseSpec spec) => cases[spec.Name] = spec;
        static CaseSpec Aot(CaseSpec spec, string expectation)
        {
            spec.ExpectationAot = expectation;
            return spec;
        }

        Add(CaseSpec.Create(
            "info",
            "ランタイム、静的データのアドレス、タグ付き値、GC の世代判定を表示する。",
            "survive",
            Cases.Info));

        Add(CaseSpec.Create(
            "roundtrip",
            "タグの付与と除去、静的データの読み出しだけを行う。",
            "survive",
            Cases.Roundtrip));

        Add(CaseSpec.Create(
            "static-root-tagged",
            "静的ルートにタグ付きの静的データアドレスを置き、full GC 後もビット列が残るか。",
            "survive",
            () => Cases.StaticRoot(TaggedStatic)));

        Add(CaseSpec.Create(
            "static-root-synthetic",
            "静的ルートに記事の例 0x8000_0001_2345_6780 を置き、full GC 後も残るか。",
            "survive",
            () => Cases.StaticRoot(SyntheticTagged)));

        Add(CaseSpec.Create(
            "local-root-tagged",
            "スタック上の object ローカルにタグ付き値を置き、full GC をまたいで残るか。",
            "survive",
            () => Cases.LocalRoot(TaggedStatic)));

        Add(CaseSpec.Create(
            "local-root-synthetic",
            "スタック上の object ローカルに記事の例を置き、full GC をまたいで残るか。",
            "survive",
            () => Cases.LocalRoot(SyntheticTagged)));

        Add(CaseSpec.Create(
            "heap-field-tagged",
            "ヒープ上のクラスの object フィールドにタグ付き値を置き、full GC 後も残るか。",
            "survive",
            () => Cases.HeapField(TaggedStatic)));

        Add(CaseSpec.Create(
            "heap-field-synthetic",
            "ヒープ上の object フィールドに記事の例を置き、full GC 後も残るか。",
            "survive",
            () => Cases.HeapField(SyntheticTagged)));

        Add(CaseSpec.Create(
            "heap-field-small",
            "1〜2^32 の小さい値を object フィールドに置き、full GC 後も残るか。",
            "survive",
            Cases.HeapFieldSmall));

        Add(Aot(CaseSpec.Create(
            "array-store-tagged",
            "object[] の要素へ普通の添字代入でタグ付き値を書く。CoreCLR の StelemRef 型検査を確認する。",
            "crash",
            Cases.ArrayStoreTagged), "survive"));

        Add(CaseSpec.Create(
            "array-raw-tagged",
            "object[] の要素へ Unsafe 経由でタグ付き値を生書きし、full GC 後も残るか。",
            "survive",
            Cases.ArrayRawTagged));

        Add(CaseSpec.Create(
            "list-store-tagged",
            "List<object?> の Add でタグ付き値を追加する。StelemRef の型検査を確認する。",
            "crash",
            Cases.ListStoreTagged));

        Add(CaseSpec.Create(
            "list-raw-tagged",
            "List<object?> の内部配列へ Unsafe 経由でタグ付き値を生書きする。",
            "survive",
            Cases.ListRawTagged));

        Add(CaseSpec.Create(
            "struct-field-tagged",
            "クラスに埋め込んだ構造体の object フィールドにタグ付き値を置く。",
            "survive",
            Cases.StructField));

        Add(CaseSpec.Create(
            "struct-array-tagged",
            "構造体配列の object フィールドにタグ付き値を置き、full GC 後も残るか。",
            "survive",
            Cases.StructArray));

        Add(CaseSpec.Create(
            "boxed-struct-tagged",
            "ボックス化した構造体の object フィールドにタグ付き値を置く。",
            "survive",
            Cases.BoxedStruct));

        Add(CaseSpec.Create(
            "real-child-control",
            "同じフィールドに本物の子を置き、GC がフィールドを走査して子を生かす対照実験。",
            "survive",
            Cases.RealChildControl));

        Add(CaseSpec.Create(
            "weak-holder-tagged",
            "タグ付き値を子に持つ親を弱参照し、親が回収されるか。",
            "survive",
            Cases.WeakHolder));

        Add(CaseSpec.Create(
            "weak-handle-tagged",
            "タグ付き値を直接 Weak GCHandle に入れ、GC 後の Target を調べる。",
            "survive",
            Cases.WeakHandle));

        Add(Aot(CaseSpec.Create(
            "weakref-tagged",
            "タグ付き値を WeakReference のコンストラクタへ渡す。CoreCLR の型検査を確認する。",
            "crash",
            Cases.WeakReferenceCase), "survive"));

        Add(CaseSpec.Create(
            "strong-handle-tagged",
            "タグ付き値を Normal GCHandle に入れ、GC 後の Target を調べる。",
            "survive",
            Cases.StrongHandle));

        Add(CaseSpec.Create(
            "pinned-handle-tagged",
            "タグ付き値を Pinned GCHandle に入れる。MethodTable を読む経路の確認。",
            "crash",
            Cases.PinnedHandle));

        Add(CaseSpec.Create(
            "getgeneration-values",
            "小さい値とタグ付き値を GC.GetGeneration に渡し、範囲外の戻り値を調べる。",
            "survive",
            Cases.GetGenerationValues));

        Add(CaseSpec.Create(
            "gettype-tagged",
            "タグ付き値の GetType() を呼ぶ。型情報の読み出しの確認。",
            "crash",
            Cases.GetTypeCase));

        Add(CaseSpec.Create(
            "hash-tagged",
            "タグ付き値の RuntimeHelpers.GetHashCode() を呼ぶ。",
            "crash",
            Cases.GetHashCodeCase));

        Add(CaseSpec.Create(
            "tostring-tagged",
            "タグ付き値の ToString() を呼ぶ。仮想呼び出しの確認。",
            "crash",
            Cases.ToStringCase));

        Add(CaseSpec.Create(
            "is-string-tagged",
            "タグ付き値に is string を適用する。型テストの確認。",
            "crash",
            Cases.IsStringCase));

        Add(CaseSpec.Create(
            "valuetype-equals",
            "タグ付き値を object フィールドに持つ構造体同士を既定の Equals で比較する。",
            "crash",
            Cases.ValueTypeEquals));

        Add(CaseSpec.Create(
            "array-copy-tagged",
            "object[] から object[] へタグ付き値を Array.Copy で移す。",
            "survive",
            Cases.ArrayCopy));

        Add(CaseSpec.Create(
            "write-barrier-workstation",
            "Gen2 に昇格した親のフィールドへ、若い子とタグ付き値を書き込む（Workstation GC）。",
            "survive",
            Cases.WriteBarrier));

        Add(CaseSpec.Create(
            "write-barrier-server",
            "同じ書き込みを Server GC で行う。",
            "survive",
            Cases.WriteBarrier,
            ("DOTNET_gcServer", "1")));

        Add(CaseSpec.Create(
            "finalizer-tagged",
            "タグ付き値をフィールドに持つファイナライザー付きオブジェクトを回収する。",
            "survive",
            Cases.Finalizer));

        Add(CaseSpec.Create(
            "suppress-finalize-tagged",
            "タグ付き値に GC.SuppressFinalize を適用する。",
            "crash",
            Cases.SuppressFinalize));

        Add(CaseSpec.Create(
            "conditional-weak-table-tagged",
            "タグ付き値を ConditionalWeakTable のキーにする。",
            "crash",
            Cases.ConditionalWeakTable));

        Add(CaseSpec.Create(
            "heap-verify-control",
            "本物の子をフィールドに置き、DOTNET_HeapVerify=1 で full GC する対照実験。",
            "survive",
            Cases.HeapVerifyControl,
            ("DOTNET_HeapVerify", "1"),
            ("COMPlus_HeapVerify", "1")));

        Add(CaseSpec.Create(
            "heap-verify-tagged",
            "タグ付き値をフィールドに置き、DOTNET_HeapVerify=1 で full GC する。",
            "crash",
            () => Cases.HeapVerifyTagged(TaggedStatic),
            ("DOTNET_HeapVerify", "1"),
            ("COMPlus_HeapVerify", "1")));

        Add(CaseSpec.Create(
            "heap-verify-small",
            "小さい値（最初は 1）をフィールドに置き、DOTNET_HeapVerify=1 で full GC する。",
            "crash",
            Cases.HeapVerifySmall,
            ("DOTNET_HeapVerify", "1"),
            ("COMPlus_HeapVerify", "1")));

        Add(CaseSpec.Create(
            "heap-verify-array-tagged",
            "object[] にタグ付き値を置き、DOTNET_HeapVerify=1 で full GC する。",
            "crash",
            Cases.HeapVerifyArrayTagged,
            ("DOTNET_HeapVerify", "1"),
            ("COMPlus_HeapVerify", "1")));

        return cases;
    }

    private static class Cases
    {
        public static void Info()
        {
            Program.Write("framework", RuntimeInformation.FrameworkDescription);
            Program.Write("version", Environment.Version.ToString());
            Program.Write("arch", RuntimeInformation.ProcessArchitecture.ToString());
            Program.Write("os", RuntimeInformation.OSDescription);
            Program.Write("server_gc", GCSettings.IsServerGC.ToString());
            Program.Write("latency", GCSettings.LatencyMode.ToString());
            Program.Write("total_memory", GC.GetTotalMemory(forceFullCollection: false).ToString());
            Program.Write("total_available", GC.GetGCMemoryInfo().TotalAvailableMemoryBytes.ToString());

            nuint staticAddress = StaticData.ProbeAddress;
            nuint tagged = Bits.AddTag(staticAddress);
            Program.Write("static_address", staticAddress);
            Program.Write("static_address_has_bit63", Bits.HasTag(staticAddress).ToString());
            Program.Write("tagged_static", tagged);
            Program.Write("tagged_untagged", Bits.RemoveTag(tagged));
            Program.Write("synthetic", SyntheticTagged);
            Program.Write("tag_bit", unchecked((nuint)Bits.TagBit));

            unsafe
            {
                Program.Write("probe_direct", (*(byte*)staticAddress).ToString("X2"));
                Program.Write("probe_via_untagged", (*(byte*)Bits.RemoveTag(tagged)).ToString("X2"));
                Program.Write("probe_int_direct", (*(int*)StaticData.ProbeIntAddress).ToString("X8"));
            }

            var real = GC.AllocateUninitializedArray<byte>(16);
            Program.Write("real_object_address", Bits.Value(real));
            Program.Write("real_object_generation", GenerationText(real));
            GC.KeepAlive(real);

            // Addresses of pinned arrays are certainly GC-heap addresses; this is a
            // rough proxy for where the managed heap currently sits.
            var pinned = new object[256];
            for (int i = 0; i < pinned.Length; i++)
            {
                pinned[i] = GC.AllocateUninitializedArray<byte>(64, pinned: true);
            }

            nuint min = nuint.MaxValue;
            nuint max = 0;
            foreach (var item in pinned)
            {
                nuint address = Bits.Value(item);
                if (address < min) min = address;
                if (address > max) max = address;
            }

            Program.Write("heap_probe_min", min);
            Program.Write("heap_probe_max", max);
            GC.KeepAlive(pinned);

            Program.Write("generation_of_null", GenerationText(null));
            foreach (nuint value in SmallValues.Append(SyntheticTagged).Append(unchecked((nuint)ulong.MaxValue)))
            {
                object? box = Bits.Ref(value);
                Program.Write($"generation_{value:X16}", GenerationText(box));
                GC.KeepAlive(box);
            }
        }

        public static void Roundtrip()
        {
            nuint address = StaticData.ProbeAddress;
            nuint tagged = Bits.AddTag(address);
            nuint untagged = Bits.RemoveTag(tagged);

            Program.Write("address", address);
            Program.Write("tagged", tagged);
            Program.Write("untagged", untagged);
            Program.Write("tag_set", Bits.HasTag(tagged).ToString());
            Program.Write("roundtrip_equal", (address == untagged).ToString());

            unsafe
            {
                Program.Write("probe", (*(byte*)untagged).ToString("X2"));
                Program.Write("probe_expected", StaticData.Probe.ToString("X2"));
            }
        }

        public static void StaticRoot(nuint bits)
        {
            Program.StaticRoot = Bits.Ref(bits);
            Program.FullCollect();
            nuint after = Bits.Value(Program.StaticRoot);
            Program.Write("before", bits);
            Program.Write("after", after);
            Program.Write("same", (bits == after).ToString());
            Program.StaticRoot = null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void LocalRoot(nuint bits)
        {
            object? local = Bits.Ref(bits);
            Program.FullCollect();
            GC.KeepAlive(local);
            nuint after = Bits.Value(local);
            Program.Write("before", bits);
            Program.Write("after", after);
            Program.Write("same", (bits == after).ToString());
        }

        public static void HeapField(nuint bits)
        {
            var holder = new Holder { Value = Bits.Ref(bits) };
            Program.FullCollect();
            nuint after = Bits.Value(holder.Value);
            Program.Write("before", bits);
            Program.Write("after", after);
            Program.Write("same", (bits == after).ToString());
            GC.KeepAlive(holder);
        }

        public static void HeapFieldSmall()
        {
            foreach (nuint value in SmallValues)
            {
                var holder = new Holder { Value = Bits.Ref(value) };
                Program.FullCollect();
                nuint after = Bits.Value(holder.Value);
                Program.Write($"value_{value:X}", after);
                Program.Write($"same_{value:X}", (value == after).ToString());
                GC.KeepAlive(holder);
            }
        }

        public static void ArrayStoreTagged()
        {
            var array = new object?[4];
            array[0] = Bits.Ref(TaggedStatic);
            Program.Write("element_0", Bits.Value(array[0]));
            GC.KeepAlive(array);
        }

        public static void ArrayRawTagged()
        {
            var array = new object?[4];
            RawSet(array, 0, TaggedStatic);
            RawSet(array, 1, 0x4000);
            RawSet(array, 2, SyntheticTagged);
            Program.FullCollect();
            Program.Write("element_0", Bits.Value(array[0]));
            Program.Write("element_1", Bits.Value(array[1]));
            Program.Write("element_2", Bits.Value(array[2]));
            Program.Write("element_3_is_null", (array[3] is null).ToString());
            GC.KeepAlive(array);
        }

        public static void ListStoreTagged()
        {
            var list = new List<object?> { Bits.Ref(TaggedStatic) };
            Program.Write("count", list.Count.ToString());
            GC.KeepAlive(list);
        }

        public static void ListRawTagged()
        {
            var list = new List<object?> { new object(), new object() };
            Span<object?> span = CollectionsMarshal.AsSpan(list);
            Unsafe.As<object?, nuint>(ref span[0]) = TaggedStatic;
            Unsafe.As<object?, nuint>(ref span[1]) = 0x4000;
            Program.FullCollect();
            Program.Write("element_0", Bits.Value(list[0]));
            Program.Write("element_1", Bits.Value(list[1]));
            GC.KeepAlive(list);
        }

        private static void RawSet(object?[] array, int index, nuint bits)
        {
            ref object? slot = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(array), index);
            Unsafe.As<object?, nuint>(ref slot) = bits;
        }

        public static void StructField()
        {
            var holder = new HolderOfStruct { Inner = new ValueHolder { Value = Bits.Ref(TaggedStatic) } };
            Program.FullCollect();
            nuint after = Bits.Value(holder.Inner.Value);
            Program.Write("after", after);
            Program.Write("same", (after == TaggedStatic).ToString());
            GC.KeepAlive(holder);
        }

        public static void StructArray()
        {
            var array = new ValueHolder[2];
            array[0].Value = Bits.Ref(TaggedStatic);
            array[1].Value = Bits.Ref(0x4000);
            Program.FullCollect();
            Program.Write("element_0", Bits.Value(array[0].Value));
            Program.Write("element_1", Bits.Value(array[1].Value));
            GC.KeepAlive(array);
        }

        public static void BoxedStruct()
        {
            object boxed = new ValueHolder { Value = Bits.Ref(TaggedStatic) };
            Program.FullCollect();
            nuint after = Bits.Value(((ValueHolder)boxed).Value);
            Program.Write("after", after);
            Program.Write("same", (after == TaggedStatic).ToString());
            GC.KeepAlive(boxed);
        }

        public static void RealChildControl()
        {
            var holder = new Holder();
            var child = new byte[4096];
            var weak = new WeakReference(child);
            holder.Value = child;
            nuint before = Bits.Value(holder.Value);
            child = null!;

            Program.FullCollect();

            nuint after = Bits.Value(holder.Value);
            Program.Write("weak_alive", weak.IsAlive.ToString());
            Program.Write("same_reference", ReferenceEquals(holder.Value, weak.Target).ToString());
            Program.Write("before", before);
            Program.Write("after", after);
            Program.Write("moved", (before != after).ToString());
            GC.KeepAlive(holder);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CreateWeakHolder(nuint bits)
        {
            var holder = new Holder { Value = Bits.Ref(bits) };
            return new WeakReference(holder);
        }

        public static void WeakHolder()
        {
            var weak = CreateWeakHolder(TaggedStatic);
            Program.FullCollect();
            Program.Write("holder_alive", weak.IsAlive.ToString());
        }

        public static void WeakHandle()
        {
            var handle = GCHandle.Alloc(Bits.Ref(TaggedStatic), GCHandleType.Weak);
            try
            {
                Program.FullCollect();
                Program.Write("allocated", handle.IsAllocated.ToString());
                Program.Write("target", Bits.Value(handle.Target));
                Program.Write("target_is_null", (handle.Target is null).ToString());
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
            }
        }

        public static void WeakReferenceCase()
        {
            var weak = new WeakReference(Bits.Ref(TaggedStatic));
            Program.FullCollect();
            Program.Write("alive", weak.IsAlive.ToString());
            Program.Write("target", Bits.Value(weak.Target));
            Program.Write("target_is_null", (weak.Target is null).ToString());
        }

        public static void StrongHandle()
        {
            var handle = GCHandle.Alloc(Bits.Ref(TaggedStatic), GCHandleType.Normal);
            try
            {
                Program.FullCollect();
                Program.Write("target", Bits.Value(handle.Target));
                Program.Write("same", (Bits.Value(handle.Target) == TaggedStatic).ToString());
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
            }
        }

        public static void PinnedHandle()
        {
            var handle = GCHandle.Alloc(Bits.Ref(TaggedStatic), GCHandleType.Pinned);
            try
            {
                Program.Write("target", Bits.Value(handle.Target));
                Program.Write("addr", (nuint)handle.AddrOfPinnedObject());
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
            }
        }

        public static void GetGenerationValues()
        {
            foreach (nuint value in new nuint[] { 0, 1, 0xFF, 0xFFF, 0x3FFF, 0x4000, 0xFFFF, 0x1_0000, 0xFF_FFFF, 0x100_0000, 0xFFFF_FFFF, SyntheticTagged, unchecked((nuint)ulong.MaxValue) })
            {
                object? box = Bits.Ref(value);
                Program.Write($"generation_{value:X16}", GenerationText(box));
                GC.KeepAlive(box);
            }
        }

        private static string GenerationText(object? value)
        {
            try
            {
                return GC.GetGeneration(value!).ToString();
            }
            catch (Exception ex)
            {
                return ex.GetType().Name;
            }
        }

        public static void GetTypeCase()
        {
            Type type = Bits.Ref(TaggedStatic)!.GetType();
            Program.Write("type", type.FullName ?? type.Name);
        }

        public static void GetHashCodeCase()
        {
            int hash = RuntimeHelpers.GetHashCode(Bits.Ref(TaggedStatic)!);
            Program.Write("hash", hash.ToString("X8"));
        }

        public static void ToStringCase()
        {
            string text = Bits.Ref(TaggedStatic)!.ToString() ?? "";
            Program.Write("text", text);
        }

        public static void IsStringCase()
        {
            bool isString = Bits.Ref(TaggedStatic) is string;
            Program.Write("is_string", isString.ToString());
        }

        public static void ValueTypeEquals()
        {
            var left = new ValueHolder { Value = Bits.Ref(TaggedStatic) };
            var right = new ValueHolder { Value = Bits.Ref(TaggedStatic) };
            bool equal = left.Equals(right);
            Program.Write("equals", equal.ToString());
        }

        public static void ArrayCopy()
        {
            var source = new object?[3];
            source[0] = new object();
            source[1] = new object();
            source[2] = new object();
            RawSet(source, 0, TaggedStatic);
            RawSet(source, 1, 0x4000);

            var destination = new object?[source.Length];
            Array.Copy(source, destination, source.Length);
            Program.FullCollect();
            Program.Write("element_0", Bits.Value(destination[0]));
            Program.Write("element_1", Bits.Value(destination[1]));
            Program.Write("element_2_not_null", (destination[2] is not null).ToString());
            GC.KeepAlive(source);
            GC.KeepAlive(destination);
        }

        public static void WriteBarrier()
        {
            var holder = new Holder();
            Program.FullCollect(); // promote holder to the oldest generation

            var child = new object();
            var weak = new WeakReference(child);
            holder.Value = child;
            child = null!;
            Program.CollectGen0();

            Program.Write("child_alive_after_gen0", weak.IsAlive.ToString());
            Program.Write("holder_generation", GC.GetGeneration(holder).ToString());

            holder.Value = Bits.Ref(TaggedStatic);
            Program.CollectGen0();
            Program.Write("tagged_after_gen0", Bits.Value(holder.Value));
            Program.Write("tagged_same", (Bits.Value(holder.Value) == TaggedStatic).ToString());

            Program.FullCollect();
            Program.Write("tagged_after_full", Bits.Value(holder.Value));
            GC.KeepAlive(holder);
            GC.KeepAlive(weak);
        }

        public static void Finalizer()
        {
            WeakReference weak = CreateFinalizable(TaggedStatic);
            Program.FullCollect();
            Program.Write("finalized_count", FinalizableHolder.Finalized.ToString());
            Program.Write("alive", weak.IsAlive.ToString());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CreateFinalizable(nuint bits)
        {
            var holder = new FinalizableHolder { Value = Bits.Ref(bits) };
            return new WeakReference(holder);
        }

        public static void SuppressFinalize()
        {
            GC.SuppressFinalize(Bits.Ref(TaggedStatic)!);
            Program.Write("suppressed", "true");
        }

        public static void ConditionalWeakTable()
        {
            var table = new ConditionalWeakTable<object, object>();
            table.Add(Bits.Ref(TaggedStatic)!, new object());
            Program.Write("added", "true");
        }

        public static void HeapVerifyControl()
        {
            var holder = new Holder { Value = new object() };
            var weak = new WeakReference(holder.Value);
            Program.FullCollect();
            Program.Write("child_alive", weak.IsAlive.ToString());
            GC.KeepAlive(holder);
        }

        public static void HeapVerifyTagged(nuint bits)
        {
            var holder = new Holder { Value = Bits.Ref(bits) };
            Program.FullCollect();
            Program.Write("after", Bits.Value(holder.Value));
            GC.KeepAlive(holder);
        }

        public static void HeapVerifySmall()
        {
            foreach (nuint value in new nuint[] { 1, 0x3FFF, 0x4000, 0xFFFF })
            {
                var holder = new Holder { Value = Bits.Ref(value) };
                Program.FullCollect();
                Program.Write($"after_{value:X}", Bits.Value(holder.Value));
                GC.KeepAlive(holder);
            }
        }

        public static void HeapVerifyArrayTagged()
        {
            var array = new object?[2];
            array[1] = new object();
            RawSet(array, 0, TaggedStatic);
            Program.FullCollect();
            Program.Write("element_0", Bits.Value(array[0]));
            GC.KeepAlive(array);
        }
    }
}
