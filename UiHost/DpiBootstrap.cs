using System.Runtime.CompilerServices;
using LTools.Core;

namespace LTools.UiHost;

/// <summary>
/// UiHost 入口程序集级 DPI 初始化：模块初始化器在 Main 之前、WPF 加载之前运行，
/// 保证 Debug 剥清单构建下 UiHost 仍是 PerMonitorV2（不能只靠引用的 LTools.dll）。
/// </summary>
internal static class DpiBootstrap
{
    [ModuleInitializer]
    internal static void Init() => DpiInitializer.EnsurePerMonitorV2();
}
