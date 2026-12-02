using System;
using System.Runtime.InteropServices;

namespace LTools.Native;

/// <summary>
/// Snow Shot 的拼接引擎（<c>snow-stitch-images-c</c>，GPL-3.0-or-later）的 C API 绑定。
/// </summary>
/// <remarks>
/// <para>
/// 这是**直接用上游引擎**，不是移植：ORB + SSIM 的候选打分、参考帧合成、分块画布、
/// 四方向扩展（EXTENDED_TOP / BOTTOM / LEFT / RIGHT）全部由它做，速度是 Rust + SIMD 的。
/// C# 这边只负责抓帧、把 RGBA 像素喂进去、把结果搬成 WPF 位图。
/// </para>
/// <para>
/// 结构体与 <c>snow_capture.h</c> / <c>snow_stitch_images.h</c> 逐字段对齐；
/// 保留字段拆成逐个 <c>uint</c> 而不是 <c>fixed</c> 数组，免得开 <c>AllowUnsafeBlocks</c>。
/// 枚举在 C 里是 <c>int</c>，这里也用 <see cref="int"/>。
/// </para>
/// </remarks>
internal static class SnowStitch
{
    internal const string Dll = "snow_stitch_images_c";

    // ============ 结构体 ============

    [StructLayout(LayoutKind.Sequential)]
    internal struct Config
    {
        public uint StructSize;
        public uint MaxOutputHeight;
        public ulong MaxOutputPixels;
        public uint MinOverlapRows;
        public float MinOverlapRatio;
        public uint AcceptedHistoryCapacity;
        public uint Axis;
        public uint Reserved0;
        public uint Reserved1;
        public uint Reserved2;
        public uint Reserved3;
        public uint Reserved4;
        public uint Reserved5;
        public uint Reserved6;
        public uint Reserved7;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MatchMetrics
    {
        public float Score;
        public float SecondScore;
        public float ContentCoverage;
        public float InlierRatio;
        public uint FeatureSupport;
        public uint ReferenceCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FrameOutcome
    {
        public int Event;
        public int UnmatchedReason;
        public int MatchedReferenceOffsetY;
        public byte HasMatchedReferenceOffsetY;
        public byte Reserved0;
        public byte Reserved1;
        public byte Reserved2;
        public MatchMetrics Metrics;
        public uint AddedRows;
        public uint OutputWidth;
        public uint OutputHeight;
        public uint DeltaTop;
        public uint DeltaRows;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MutableImageInfo
    {
        public uint Width;
        public uint Height;
        public uint StrideBytes;
        public IntPtr RgbaBytes;
        public nuint RgbaLen;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ImageInfo
    {
        public uint Width;
        public uint Height;
        public uint StrideBytes;
        public IntPtr RgbaBytes;
        public nuint RgbaLen;
    }

    // ============ 枚举 ============

    internal static class FrameEvent
    {
        public const int Initial = 0;
        public const int ExtendedTop = 1;
        public const int ExtendedBottom = 2;
        public const int Covered = 3;
        public const int Duplicate = 4;
        public const int Unmatched = 5;
        public const int ExtendedLeft = 6;
        public const int ExtendedRight = 7;
    }

    internal static class Axis
    {
        public const uint Vertical = 0;
        public const uint Horizontal = 1;
    }

    // ============ 帧池 / 会话 ============

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_frame_pool_create(uint width, uint height, nuint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void snow_stitch_frame_pool_destroy(IntPtr pool);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_frame_pool_acquire_for_overwrite(IntPtr pool);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte snow_stitch_frame_buffer_info(IntPtr frame, out MutableImageInfo info);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void snow_stitch_frame_buffer_destroy(IntPtr frame);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte snow_stitch_config_default(out Config config);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_session_create(in Config config);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void snow_stitch_session_destroy(IntPtr session);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte snow_stitch_session_reset(IntPtr session);

    /// <summary>推一帧进来。**总是**消费 <paramref name="frame"/> 并把调用方的槽位设成 <c>null</c>。</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte snow_stitch_session_push_owned(IntPtr session, ref IntPtr frame,
        out FrameOutcome outcome);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_session_render_scaled_axis(IntPtr session,
        uint start, uint span, uint width, uint height);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_session_snapshot_axis(IntPtr session, uint start, uint end);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void snow_stitch_snapshot_destroy(IntPtr snapshot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_snapshot_render_scaled(IntPtr snapshot, uint width, uint height);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_snapshot_materialize(IntPtr snapshot);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern byte snow_stitch_owned_image_info(IntPtr image, out ImageInfo info);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void snow_stitch_owned_image_destroy(IntPtr image);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr snow_stitch_last_error_message();

    /// <summary>读最近一次错误（UTF-8）；拿不到就返回空串。</summary>
    internal static string LastError()
    {
        try
        {
            var pointer = snow_stitch_last_error_message();
            return pointer == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(pointer) ?? "";
        }
        catch
        {
            return "";
        }
    }
}
