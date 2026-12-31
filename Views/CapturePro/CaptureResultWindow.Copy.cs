using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Native;

namespace LTools.Views.CapturePro;

/// <summary>CaptureResultWindow 的「复制 / 关闭」部分。</summary>
public partial class CaptureResultWindow : Window
{
    // ============ 复制 / 关闭 ============

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyCurrent();

    private void CopyCurrent()
    {
        switch (_tab)
        {
            case "table":
                // 有选区就复制选中的格子，没有就整张表（HTML + 文本一起写）
                TableCopySelection();
                break;
            case "qr":
                Copy(_result?.QrText);
                break;
            case "markdown":
                CopyConversion(asHtml: false);
                break;
            case "html":
                CopyConversion(asHtml: true);
                break;
            case "document":
                CopyDocument();
                break;
            case "latex":
                CopyLatex();
                break;
            default:
                // 译文模式：有选区先复制选中译文，否则复制当前可见译文；
                // 开了「复制成图片」只有全部翻译单元完成才允许（未完成 / 部分失败拒绝并说明原因）。
                if (_translatedLines != null)
                {
                    if (TranslationStore.CopyAsImage)
                    {
                        string blocked = TranslationImageBlockReason();
                        if (blocked.Length > 0)
                        {
                            ToastService.Show(blocked, "识别结果", 3200, ToastKind.warning);
                            break;
                        }

                        if (RenderTranslationImage() is { } image)
                        {
                            if (!NativeClipboard.SetImage(image))
                                ToastService.Show("复制失败（剪贴板被占用）", "识别结果", ToastService.LongMs,
                                    ToastKind.error);
                            break;
                        }

                        ToastService.Show("译文渲染失败，无法复制为图片", "识别结果", 2600, ToastKind.warning);
                        break;
                    }

                    string selectedTranslation = OcrCanvas.TranslationSelectionText;
                    string translationText = selectedTranslation.Length > 0
                        ? selectedTranslation
                        : TranslationExportRules.VisibleText(_translatedLines);
                    if (translationText.Length == 0)
                    {
                        ToastService.Show("没有可复制的译文", "识别结果", 1600, ToastKind.warning);
                        break;
                    }

                    if (Copy(translationText))
                    {
                        string missing = TranslationMissingHint();
                        if (missing.Length > 0)
                            ToastService.Show(missing, "识别结果", 2800, ToastKind.warning);
                    }

                    break;
                }

                // 有选区就复制选中的，没有就整份（与上游识别窗的复制语义一致）
                if (_model == null)
                {
                    Copy(_result?.Text);
                }
                else
                {
                    Copy(_model.HasSelection ? _model.SelectionText() : _model.AllText);
                }

                break;
        }
    }

    private static bool Copy(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            ToastService.Show("没有可复制的内容", "识别结果", 1600);
            return false;
        }

        if (!NativeClipboard.SetText(text))
        {
            ToastService.Show("复制失败（剪贴板被占用）", "识别结果", ToastService.LongMs, ToastKind.error);
            return false;
        }

        return true;
    }

    /// <summary>
    /// 复制 Markdown / HTML（照上游 <c>imageConversionClipboardMimeData</c>）：
    /// **选了就复制选中那段**，没选就复制整份源码；HTML 另外写一份 text/html 剪贴板格式。
    /// </summary>
    private void CopyConversion(bool asHtml)
    {
        if (_conversion.IsEmpty)
        {
            ToastService.Show("没有可复制的内容", "识别结果", 1600);
            return;
        }

        string selected = ConversionPage.SelectedText;

        string text = selected.Length > 0 ? selected : (asHtml ? _conversion.Html : _conversion.Markdown);
        if (text.Length == 0)
        {
            ToastService.Show("没有可复制的内容", "识别结果", 1600);
            return;
        }

        bool ok;
        if (asHtml)
        {
            // 选中那段没有富文本结构，包一层段落再当 HTML 写；整份源码本身就是 HTML
            string html = selected.Length > 0
                ? "<p>" + EscapeHtml(selected).Replace("\r\n", "<br>").Replace("\n", "<br>") + "</p>"
                : _conversion.Html;
            ok = NativeClipboard.SetHtmlAndText(html, text);
        }
        else
        {
            ok = NativeClipboard.SetText(text);
        }

        if (!ok) ToastService.Show("复制失败（剪贴板被占用）", "识别结果", ToastService.LongMs, ToastKind.error);
    }

    private static string EscapeHtml(string text) => text
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        // 双击标题栏 = 最大化 / 还原（和系统窗口一致）
        if (e.ClickCount >= 2)
        {
            ToggleMaximize();
            return;
        }

        if (_maximized) return;      // 最大化时标题栏不拖：双击还原，别把窗口拽成半屏

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标已经松开（快速点击）：没有可拖的循环，忽略
        }
    }

}
