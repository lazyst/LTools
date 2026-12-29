namespace LTools.Features.Floating;

/// <summary>面板磁贴右键菜单里「悬浮 / 取消悬浮 / 显示悬浮」的文案（纯逻辑，自测直接断言）。</summary>
internal static class FloatingMenuText
{
    public static string Action(bool floating, bool onDesktop) =>
        Toggle("此动作", floating, onDesktop);

    public static string Feature(bool floating, bool onDesktop) =>
        Toggle("此功能", floating, onDesktop);

    private static string Toggle(string noun, bool floating, bool onDesktop) =>
        !floating ? $"悬浮{noun}" : onDesktop ? "取消悬浮" : "显示悬浮";
}
