using System.Runtime.CompilerServices;

namespace TaggedReferenceLab;

/// <summary>
/// 1 ワードに「通常の object 参照」と「bit 63 を立てた静的データのアドレス」を
/// 同居させるための最小限の操作。値の検証はせず、ビット列だけを扱う。
/// </summary>
internal static class Bits
{
    /// <summary>タグに使う bit 63。</summary>
    public const ulong TagBit = 1UL << 63;

    public static readonly nuint Tag = unchecked((nuint)TagBit);

    /// <summary>任意のビット列を object 参照として読み替える。</summary>
    /// <remarks>
    /// Unsafe.BitCast は .NET 10 で参照型を対象にすると NotSupportedException を投げる。
    /// 記事と同じく 2 型引数の Unsafe.As を使う。
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static object? Ref(nuint bits) => Unsafe.As<nuint, object?>(ref bits);

    /// <summary>object 参照のビット列をそのまま取り出す。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nuint Value(object? reference) => Unsafe.As<object?, nuint>(ref reference);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nuint AddTag(nuint address) => address | Tag;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nuint RemoveTag(nuint taggedAddress) => taggedAddress & ~Tag;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasTag(nuint value) => (value & Tag) != 0;

    public static string Hex(nuint value) => $"0x{value:X16}";
}
