using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;

namespace LTools.Features.Guide;

/// <summary>
/// 操作指南的三种输出：Markdown（正文）、HTML（自包含一页）、给 AI 的明细。
/// </summary>
/// <remarks>
/// <para>
/// 三份都由 <see cref="GuideDto"/> 现算，**不落第二份数据**；改格式只改这里。
/// Markdown / HTML 里的图片一律相对路径（<c>images/001.png</c>），整包可以拷走、发人、丢给 agent。
/// </para>
/// <para>
/// 给 AI 的那份额外带一张「步骤 / 操作 / 窗口 / 图片」表——正文里不出现，避免污染教程。
/// </para>
/// </remarks>
internal static class GuideDocument
{
    /// <summary>正文：步骤 N + 说明 + 截图。</summary>
    /// <param name="imageRoot">图片前缀（导出到别处时用）；空 = 相对路径。</param>
    public static string Markdown(GuideDto dto, string? imageRoot = null)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(Title(dto));
        sb.AppendLine();

        var meta = new List<string>();
        if (When(dto) is { Length: > 0 } when) meta.Add("录制于 " + when);
        meta.Add($"共 {dto.Steps.Count} 步");
        if (Duration(dto.DurationMs) is { Length: > 0 } span) meta.Add("用时 " + span);
        sb.Append("> ").AppendLine(string.Join(" · ", meta));
        sb.AppendLine();

        foreach (var step in dto.Steps)
        {
            sb.Append("## 步骤 ").AppendLine(step.Index.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine();

            if (step.Text.Trim() is { Length: > 0 } text)
            {
                sb.AppendLine(text.Trim());
                sb.AppendLine();
            }

            if (step.Image.Length > 0)
            {
                sb.Append("![](").Append(ImageUrl(step, imageRoot)).AppendLine(")");
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    /// <summary>一页自包含的 HTML（样式内联、图片相对路径、可直接打印成 PDF）。</summary>
    public static string Html(GuideDto dto)
    {
        string title = WebUtility.HtmlEncode(Title(dto));

        var meta = new List<string>();
        if (When(dto) is { Length: > 0 } when) meta.Add("录制于 " + when);
        meta.Add($"共 {dto.Steps.Count} 步");
        if (Duration(dto.DurationMs) is { Length: > 0 } span) meta.Add("用时 " + span);

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"zh-CN\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<title>").Append(title).AppendLine("</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("""
            :root { color-scheme: light dark; }
            * { box-sizing: border-box; }
            body { margin: 0; padding: 40px 20px 64px; background: #f7f7f8; color: #1f2328;
                   font: 16px/1.7 "Segoe UI", "Microsoft YaHei", system-ui, sans-serif; }
            main { max-width: 880px; margin: 0 auto; }
            h1 { font-size: 28px; line-height: 1.35; margin: 0 0 8px; }
            .meta { color: #6b7280; font-size: 14px; margin-bottom: 32px; }
            section { background: #fff; border: 1px solid #e5e7eb; border-radius: 10px;
                      padding: 20px 22px; margin-bottom: 20px; }
            h2 { font-size: 17px; margin: 0 0 12px; color: #111827; }
            p.caption { margin: 0 0 14px; white-space: pre-wrap; }
            img { display: block; max-width: 100%; height: auto; border: 1px solid #e5e7eb;
                  border-radius: 8px; }
            footer { color: #9ca3af; font-size: 13px; margin-top: 40px; text-align: center; }
            @media print {
              body { background: #fff; padding: 0; }
              section { break-inside: avoid; border: 0; padding: 0 0 18px; }
            }
            """);
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("<main>");
        sb.Append("<h1>").Append(title).AppendLine("</h1>");
        sb.Append("<div class=\"meta\">").Append(WebUtility.HtmlEncode(string.Join(" · ", meta)))
            .AppendLine("</div>");

        foreach (var step in dto.Steps)
        {
            sb.AppendLine("<section>");
            sb.Append("<h2>步骤 ").Append(step.Index.ToString(CultureInfo.InvariantCulture))
                .AppendLine("</h2>");

            if (step.Text.Trim() is { Length: > 0 } text)
                sb.Append("<p class=\"caption\">").Append(WebUtility.HtmlEncode(text.Trim()))
                    .AppendLine("</p>");

            if (step.Image.Length > 0)
            {
                sb.Append("<img src=\"").Append(WebUtility.HtmlEncode(step.Image))
                    .Append("\" alt=\"步骤 ").Append(step.Index.ToString(CultureInfo.InvariantCulture))
                    .AppendLine("\">");
            }

            sb.AppendLine("</section>");
        }

        sb.AppendLine("<footer>由 LTools 操作指南生成</footer>");
        sb.AppendLine("</main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    /// <summary>
    /// 给 AI / agent 的一份：正文 + 一张操作明细表（窗口、坐标、绝对图片路径）。
    /// </summary>
    /// <param name="imageRoot">图片的绝对目录（<c>guides/&lt;id&gt;</c>），拼在相对路径前面。</param>
    public static string AiText(GuideDto dto, string? imageRoot = null)
    {
        var sb = new StringBuilder(Markdown(dto, imageRoot));
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine("## 操作明细（供 AI）");
        sb.AppendLine();
        sb.AppendLine("| 步骤 | 操作 | 窗口 | 图片 |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var step in dto.Steps)
        {
            string window = step.Window is { } w
                ? Cell(string.Join(" · ", new[] { w.Exe, w.Title }.Where(s => s.Length > 0)))
                : "";
            string image = step.Image.Length > 0 ? Cell(ImageUrl(step, imageRoot)) : "";
            sb.Append("| ").Append(step.Index.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(Cell(GuideStepKinds.Describe(step)))
                .Append(" | ").Append(window)
                .Append(" | ").Append(image)
                .AppendLine(" |");
        }
        return sb.ToString();
    }

    /// <summary>标题（空 = 用创建时间凑一个）。</summary>
    public static string Title(GuideDto dto) =>
        dto.Title.Trim() is { Length: > 0 } t ? t : "操作指南";

    /// <summary>创建时间的显示文本（<c>2026-12-01 15:42</c>）；解析不了返回空串。</summary>
    public static string When(GuideDto dto) =>
        DateTime.TryParse(dto.CreatedAt, CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var at)
            ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "";

    /// <summary>时长显示（<c>1 分 20 秒</c> / <c>45 秒</c> / <c>不到 1 秒</c>）；0 返回空串。</summary>
    public static string Duration(int ms)
    {
        if (ms <= 0) return "";
        int seconds = (int)Math.Round(ms / 1000.0);
        if (seconds <= 0) return "不到 1 秒";
        if (seconds < 60) return $"{seconds} 秒";
        return $"{seconds / 60} 分 {seconds % 60} 秒";
    }

    private static string ImageUrl(GuideStep step, string? imageRoot)
    {
        string rel = step.Image.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(imageRoot)) return rel;
        return imageRoot!.Replace('\\', '/').TrimEnd('/') + "/" + rel;
    }

    private static string Cell(string text) => text.Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");
}
