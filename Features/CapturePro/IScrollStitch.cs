using System;
using System.Windows.Media.Imaging;

namespace LTools.Features.CapturePro;

/// <summary>
/// 长截图拼接器的对外形状：抓帧循环只认这几个成员，底下可以是 C# 净土实现
/// （<see cref="ScrollStitch"/>，回退用）或 Snow Shot 的原生引擎（<see cref="SnowScrollStitch"/>）。
/// </summary>
/// <remarks>
/// 位移的符号约定与 <see cref="ScrollStitch.Append"/> 一致：
/// <c>&lt; 0</c> = 往下 / 往右接，<c>&gt; 0</c> = 往上 / 往左补，<c>0</c> = 没动（或内容已经在画布里），
/// <c>null</c> = 认不出。
/// </remarks>
internal interface IScrollStitch : IDisposable
{
    /// <summary>已经拼出来的长度（沿轴，物理像素）。</summary>
    int Extent { get; }

    /// <summary>成品宽（物理像素）。</summary>
    int OutputWidth { get; }

    /// <summary>成品高（物理像素）。</summary>
    int OutputHeight { get; }

    /// <summary>已经到长度 / 内存上限，调用方该收尾。</summary>
    bool Full { get; }

    /// <summary>拿第一帧当起点（同一份实例再调 = 清空重来）。</summary>
    void Start(BitmapSource frame);

    /// <summary>接下一帧，返回带符号位移（见类型注释）。</summary>
    int? Append(BitmapSource frame);

    /// <summary>收尾（原生引擎是空实现，保留是为了调用方流程一致）。</summary>
    void Finish();

    /// <summary>整张长图（物理像素，已冻结）。</summary>
    BitmapSource Render();

    /// <summary>整张长图缩进 <paramref name="maxWidth"/> × <paramref name="maxHeight"/> 的小预览。</summary>
    BitmapSource Preview(int maxWidth, int maxHeight);
}

/// <summary>按「原生 DLL 在不在」挑拼接器：在就用 Snow Shot 引擎，不在就退回 C# 实现。</summary>
internal static class ScrollStitchFactory
{
    public static IScrollStitch Create(StitchAxis axis) =>
        SnowScrollStitch.Available ? new SnowScrollStitch(axis) : new ScrollStitch(axis);

    /// <summary>当前用的是哪一个（写日志 / 状态行用）。</summary>
    public static string Backend => SnowScrollStitch.Available
        ? "Snow Shot 原生引擎"
        : "C# 净土实现（" + SnowScrollStitch.Availability + "）";
}
