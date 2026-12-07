using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.UserUi;
using ModelContextProtocol.Protocol;

namespace LTools.Core.Ai;

internal static partial class AiToolHandlers
{
    /// <summary>
    /// 把一段用户 XAML 离屏渲染成 PNG（不显示窗口、不跑事件），回执里直接带图。
    /// </summary>
    /// <remarks>
    /// agent 看不见用户屏幕，写界面只能靠「渲染出来看一眼」；这个工具只读 XAML，
    /// 不创建会话、不执行子动作，也不会把窗口留在桌面上。
    /// </remarks>
    public static CallToolResult UiPreview(string xaml, JsonElement? data)
    {
        const string Tool = "ltools_ui_preview";
        long started = Environment.TickCount64;
        try
        {
            Application app = Application.Current
                ?? throw new AiToolException("ui_unavailable", "当前进程没有 WPF Application，无法预览界面");

            PreviewResult preview = app.Dispatcher.Invoke(() => RenderPreview(xaml, data));

            AiAudit.Write(Tool, null, "ok", Environment.TickCount64 - started);
            return new CallToolResult
            {
                Content = new List<ContentBlock>
                {
                    new TextContentBlock { Text = Serialize(preview.Payload) },
                    ImageContentBlock.FromBytes(preview.Png, "image/png"),
                },
            };
        }
        catch (Exception ex)
        {
            var (code, message) = Describe(ex, Tool);
            AiAudit.Write(Tool, null, code, Environment.TickCount64 - started);
            return new CallToolResult
            {
                IsError = true,
                Content = new List<ContentBlock> { new TextContentBlock { Text = Error(Tool, code, message) } },
            };
        }
    }

    private sealed record PreviewResult(Dictionary<string, object?> Payload, byte[] Png);

    private static PreviewResult RenderPreview(string xaml, JsonElement? data)
    {
        Window? window = UiXamlLoader.Load(xaml, out string? error);
        if (window == null) throw new AiToolException("invalid_xaml", error ?? "XAML 加载失败");

        try
        {
            var state = PreviewState(data, xaml);
            window.DataContext = new UiObject(state);

            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -12_000;
            window.Top = -12_000;
            if (double.IsNaN(window.Width) || window.Width <= 0) window.Width = 900;
            if (double.IsNaN(window.Height) || window.Height <= 0) window.Height = 600;
            window.Width = Math.Clamp(window.Width, 200, 2400);
            window.Height = Math.Clamp(window.Height, 160, 2000);

            window.Show();
            window.UpdateLayout();

            int width = Math.Max(1, (int)Math.Round(window.ActualWidth));
            int height = Math.Max(1, (int)Math.Round(window.ActualHeight));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new System.IO.MemoryStream();
            encoder.Save(stream);
            byte[] png = stream.ToArray();

            string path = ImageLibrary.SaveCapture(bitmap);
            return new PreviewResult(new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["path"] = path,
                ["width"] = width,
                ["height"] = height,
                ["bytes"] = png.Length,
                ["keys"] = state.Keys.OrderBy(k => k, StringComparer.CurrentCulture).ToList(),
                ["note"] = "预览用示例数据；按钮事件不会执行。",
            }, png);
        }
        finally
        {
            try { window.Close(); } catch { /* 还没显示 */ }
        }
    }

    private static Dictionary<string, Value> PreviewState(JsonElement? data, string xaml)
    {
        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);

        if (data is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (JsonProperty property in obj.EnumerateObject())
                state[property.Name] = JsonToValue(property.Value);
        }

        // 没给值的键用示例文本，保证 TextBlock / TextBox 不会空着。
        foreach (string key in UiXamlLoader.ReferencedKeys(xaml))
            if (!state.ContainsKey(key)) state[key] = Value.FromText("示例文本");

        return state;
    }

    private static Value JsonToValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => Value.FromText(element.GetString() ?? ""),
        JsonValueKind.Number => element.TryGetDouble(out double number)
            ? Value.FromNumber(number)
            : Value.FromText(element.GetRawText()),
        JsonValueKind.True => Value.FromBool(true),
        JsonValueKind.False => Value.FromBool(false),
        JsonValueKind.Array => Value.FromList(element.EnumerateArray().Select(JsonToValue)),
        JsonValueKind.Object => Value.FromObject(element.EnumerateObject()
            .Select(property => new KeyValuePair<string, Value>(property.Name, JsonToValue(property.Value)))),
        _ => Value.Empty,
    };
}
