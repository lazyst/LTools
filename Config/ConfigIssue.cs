namespace LTools.Config;

/// <summary>
/// 一条域校验问题：<see cref="Path"/> 用配置路径语法（JSON Pointer + <c>@id</c>），
/// 供 MCP 回执按字段定位，也供编辑器取第一条消息展示。
/// </summary>
internal sealed record ConfigIssue(string Path, string Code, string Message);
