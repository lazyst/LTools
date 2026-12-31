using System;
using System.Collections.Generic;
using LTools.Native;

namespace LTools.Features;

/// <summary>
/// 钩子线程用的 UI 状态镜像（2026-11 阶段 2）。
///
/// 低级键鼠钩子跑在专用 STA 线程，回调里**不能碰任何 WPF 对象**（窗口 / 菜单 / Popup 跨线程
/// 访问会抛「另一个线程拥有该对象」）。主 UI 线程在状态变化时发布一份不可变快照，钩子线程
/// 只读快照做同步吞 / 放判定；所有 UI 副作用走 <see cref="Ui.Post"/> 排回去，不等待。
///
/// 面板、悬浮、贴图各一份独立快照：三方由各自的 UI 代码推送，互不覆盖，也不需要跨模块聚合。
/// 面板窗口矩形不进快照：只存 HWND，判「点外部」时钩子线程自己 <c>GetWindowRect</c>（纯 Win32），
/// 窗口移动 / 缩放会自动反映，不必为每次布局变化推送。
/// </summary>
internal static class HookMirror
{
    /// <summary>物理屏幕像素矩形（与 MSLLHOOKSTRUCT.pt 同一坐标系）。</summary>
    public readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        public bool Contains(int x, int y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
    }

    /// <summary>超级面板镜像。发布后不再修改，钩子线程可放心遍历数组。</summary>
    public sealed class PanelSnapshot
    {
        public bool Open;
        public bool Pinned;
        public bool Interacting;
        /// <summary>面板上正开着以面板为 Owner 的模态确认框：点确认框（即使坐标在面板外）不算点外部。</summary>
        public bool Modal;
        public bool Active;
        public IntPtr Hwnd;
        /// <summary>当前打开的右键菜单（含已展开子菜单）矩形；菜单未开为空数组。</summary>
        public Rect[] MenuRects = Array.Empty<Rect>();

        public static readonly PanelSnapshot Empty = new();
    }

    /// <summary>桌面悬浮镜像。</summary>
    public sealed class FloatSnapshot
    {
        public bool MenuOpen;
        /// <summary>所有开着的悬浮菜单（含已展开子菜单）矩形。</summary>
        public Rect[] MenuRects = Array.Empty<Rect>();
        /// <summary>可见悬浮项窗口的物理屏幕矩形（中键弹出让路用；隐藏 / 关闭的不在里面）。</summary>
        public Rect[] WindowRects = Array.Empty<Rect>();

        public static readonly FloatSnapshot Empty = new();
    }

    /// <summary>
    /// 贴图镜像：贴图窗口在宿主里，宿主推来「有没有右键菜单开着」与贴图窗口 / 隐藏手柄矩形。
    /// </summary>
    /// <remarks>
    /// 菜单只记开 / 关，不记矩形：要不要关由宿主按**真实 WPF 状态**判（点下面最上层的窗口是不是菜单），
    /// 钩子这边只负责在菜单开着时把每一下按下的坐标送回去。矩形判定在「菜单被别的窗口盖住」
    /// 时会算错（用户报过：点 OpenChamber 关不掉贴图菜单）。
    /// 窗口矩形只给中键弹出让路用（贴图窗口与收顶部后的隐藏手柄），与菜单开 / 关分开更新、互不覆盖。
    /// </remarks>
    public sealed class PinSnapshot
    {
        public bool MenuOpen;
        /// <summary>贴图窗口与隐藏手柄的物理屏幕矩形（中键弹出让路用）。</summary>
        public Rect[] WindowRects = Array.Empty<Rect>();

        public static readonly PinSnapshot Empty = new();
    }

    /// <summary>「禁止弹出」名单镜像：保存一份拷贝后不再修改，钩子线程可放心遍历。</summary>
    /// <remarks>
    /// 由 <c>PanelLibrary</c> 在加载 / 保存后发布（宿主设置页保存 → panel.json → config.changed →
    /// 执行器重读面板配置）。钩子回调只读这份快照，不碰配置与可变列表。
    /// </remarks>
    public sealed class BlockedSnapshot
    {
        private readonly string[] _entries;

        public BlockedSnapshot(IEnumerable<string> entries)
        {
            var list = new List<string>(entries);
            _entries = list.ToArray();
        }

        /// <summary>只读条目视图（含空白项，匹配时由纯函数跳过）。</summary>
        public IReadOnlyList<string> Entries => _entries;

        /// <summary>名单为空：钩子右下直接跳过所有窗口 / 进程解析（零开销）。</summary>
        public bool IsEmpty => _entries.Length == 0;

        public static readonly BlockedSnapshot Empty = new(Array.Empty<string>());
    }

    private static PanelSnapshot _panel = PanelSnapshot.Empty;
    private static FloatSnapshot _float = FloatSnapshot.Empty;
    private static PinSnapshot _pin = PinSnapshot.Empty;
    private static BlockedSnapshot _blocked = BlockedSnapshot.Empty;

    /// <summary>钩子线程读：一次 volatile 引用读，之后全是纯字段 / 数组访问。</summary>
    public static PanelSnapshot Panel => System.Threading.Volatile.Read(ref _panel);
    public static FloatSnapshot Float => System.Threading.Volatile.Read(ref _float);
    public static PinSnapshot Pin => System.Threading.Volatile.Read(ref _pin);
    public static BlockedSnapshot Blocked => System.Threading.Volatile.Read(ref _blocked);

    /// <summary>主 UI 线程写：整份替换，绝不在原对象上改字段。</summary>
    public static void PublishPanel(PanelSnapshot s) => System.Threading.Volatile.Write(ref _panel, s);
    public static void PublishFloat(FloatSnapshot s) => System.Threading.Volatile.Write(ref _float, s);
    public static void PublishPin(PinSnapshot s) => System.Threading.Volatile.Write(ref _pin, s);
    public static void PublishBlocked(BlockedSnapshot s) => System.Threading.Volatile.Write(ref _blocked, s);

    /// <summary>点是否落在面板窗口矩形内。句柄失效时 GetWindowRect 返回 false，按「不在」处理。</summary>
    public static bool PanelContains(int x, int y)
    {
        IntPtr hwnd = Panel.Hwnd;
        if (hwnd == IntPtr.Zero) return false;
        if (!Win32.GetWindowRect(hwnd, out var r)) return false;
        return x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;
    }

    /// <summary>把链路推来的扁平矩形数组（每 4 个一组 L/T/R/B）还原成物理像素矩形；坏长度 / 空矩形跳过。</summary>
    public static Rect[] RectsFromFlat(int[]? flat)
    {
        if (flat == null || flat.Length < 4) return Array.Empty<Rect>();
        var list = new List<Rect>(flat.Length / 4);
        for (int i = 0; i + 3 < flat.Length; i += 4)
        {
            var rect = new Rect(flat[i], flat[i + 1], flat[i + 2], flat[i + 3]);
            if (rect.Right > rect.Left && rect.Bottom > rect.Top) list.Add(rect);
        }
        return list.Count == 0 ? Array.Empty<Rect>() : list.ToArray();
    }

    /// <summary>点是否落在面板当前打开的右键菜单（含已展开子菜单）里。</summary>
    public static bool PanelMenuContains(int x, int y)
    {
        foreach (var r in Panel.MenuRects)
            if (r.Contains(x, y)) return true;
        return false;
    }

    /// <summary>点是否落在任一悬浮窗当前打开的右键菜单里。</summary>
    public static bool FloatMenuContains(int x, int y)
    {
        foreach (var r in Float.MenuRects)
            if (r.Contains(x, y)) return true;
        return false;
    }
}
