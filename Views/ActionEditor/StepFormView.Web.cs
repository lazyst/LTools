using System;
using System.Windows;
using System.Windows.Controls;
using LTools.Core.Actions;

namespace LTools.Views;

/// <summary>
/// <c>ui.web</c> 的凭据入口：密码 / 令牌 / 用户属于「这个应用」，不属于这一步。
/// </summary>
/// <remarks>
/// 动作 JSON 会导出、进备份、同步面板、给 MCP 的 AI 只读——所以密码永远不写进步骤参数；
/// 这里只放一个「访问密码…」按钮，点开管理器并选中这一步的 key。首次 serve 时密码自动生成，
/// 管理器里能看到并改成自己的。
/// </remarks>
public partial class StepFormView
{
    private FrameworkElement BuildWebCredentialsSection()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };

        var title = new TextBlock { Text = "访问密码 / 令牌 / 用户" };
        title.SetResourceReference(TextBlock.StyleProperty, "SectionLabel");
        panel.Children.Add(title);

        string key = WebAppKey();
        var hint = new TextBlock
        {
            Text = (key.Length > 0 ? $"应用 key：{key}。" : "")
                   + "密码与用户属于这个应用，不写进动作；首次运行会自动生成一个密码，可在管理器里查看或自己设。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        };
        hint.SetResourceReference(TextBlock.StyleProperty, "HintLabel");
        panel.Children.Add(hint);

        var button = new Button
        {
            Content = "访问密码…",
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
            MinHeight = 28,
            Padding = new Thickness(12, 3, 12, 3),
            ToolTip = "在管理器里设访问密码、看令牌、加用户（多用户）。还没运行过的应用要先跑一次。",
        };
        button.SetResourceReference(StyleProperty, "BtnGhost");
        button.Click += (_, _) => WebAppManagerWindow.Open(key.Length > 0 ? key : null);
        panel.Children.Add(button);

        return panel;
    }

    /// <summary>这一步 serve 的应用 key：<c>key</c> 参数（字面量）→ 动作 Id；读不到返回空。</summary>
    private string WebAppKey()
    {
        if (_step.In.TryGetValue("key", out StepArg? arg) && arg.Kind == StepArgKind.literal)
        {
            string typed = arg.Literal.AsText().Trim();
            if (typed.Length > 0) return typed;
        }

        return Program?.Id?.Trim() ?? "";
    }
}
