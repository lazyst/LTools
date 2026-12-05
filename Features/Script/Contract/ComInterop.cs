using System.Runtime.InteropServices;
using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>
/// 附着到已经运行的 COM 对象（Excel / Word / CAD 等）。
/// </summary>
/// <remarks>
/// <para>
/// .NET 10 的 <see cref="Marshal"/> 没有 <c>GetActiveObject</c>；这里直接走它的底层实现：
/// <c>CLSIDFromProgID</c> 取 CLSID，再调 <c>oleaut32!GetActiveObject</c>。
/// 比枚举 Running Object Table 的显示名可靠——Office 的显示名不一定是 ProgID。
/// </para>
/// <para>
/// 「目标不在运行 / 未安装」按 <see cref="ActionErrors.NotFound"/>；ProgID 写法非法、位数或权限不对
/// 按 <see cref="ActionErrors.Precondition"/>。不新建实例，也不跨运行缓存 COM 对象。
/// </para>
/// </remarks>
public static class ComInterop
{
    internal const int MkEUnavailable = unchecked((int)0x800401E3);
    internal const int RegDbEClassNotReg = unchecked((int)0x80040154);
    internal const int CoEClassString = unchecked((int)0x800401F3);

    /// <summary>错误性质映射：目标不存在 = notFound，其余按前置条件。</summary>
    internal static ActionErrorKind KindOfHResult(int hr) => hr switch
    {
        MkEUnavailable or RegDbEClassNotReg or CoEClassString => ActionErrorKind.notFound,
        _ => ActionErrorKind.precondition,
    };

    /// <summary>
    /// 取一个已运行的 COM 对象；<paramref name="progId"/> 如 <c>Excel.Application</c>。
    /// </summary>
    public static object GetActiveObject(string progId)
    {
        string id = (progId ?? "").Trim();
        if (id.Length == 0)
            throw ActionErrors.Precondition("GetActiveObject 的 ProgID 不能为空");

        int hr = CLSIDFromProgID(id, out Guid clsid);
        if (hr < 0)
        {
            // 未注册的 ProgID 在 Windows 上返回 CO_E_CLASSSTRING，而不是 REGDB_E_CLASSNOTREG，
            // 两者都归「目标不存在」，提示里同时给「装程序」和「检查写法」两个方向。
            if (hr is RegDbEClassNotReg or CoEClassString)
                throw ActionErrors.NotFound(
                    $"找不到已注册的 COM 组件：{id}（先安装目标程序，或检查 ProgID 写法，形如 Excel.Application）");

            throw ActionErrors.Precondition($"无法解析 COM ProgID「{id}」（0x{hr:X8}）");
        }

        try
        {
            GetActiveObjectNative(ref clsid, IntPtr.Zero, out object active);
            return active;
        }
        catch (COMException ex) when (KindOfHResult(ex.HResult) == ActionErrorKind.notFound)
        {
            throw ActionErrors.NotFound(
                $"没有正在运行的 COM 实例：{id}（先启动目标程序再试；不会自动新开实例）", ex);
        }
        catch (COMException ex)
        {
            throw ActionErrors.Precondition(
                $"附着 COM 实例「{id}」失败（0x{ex.HResult:X8}）：{ex.Message}", ex);
        }
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int CLSIDFromProgID(
        [MarshalAs(UnmanagedType.LPWStr)] string progId, out Guid clsid);

    [DllImport("oleaut32.dll", EntryPoint = "GetActiveObject", PreserveSig = false)]
    private static extern void GetActiveObjectNative(
        ref Guid rclsid, IntPtr reserved,
        [MarshalAs(UnmanagedType.IUnknown)] out object active);
}
