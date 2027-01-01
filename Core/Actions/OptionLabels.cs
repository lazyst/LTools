using System;
using System.Collections.Generic;

namespace LTools.Core.Actions;

/// <summary>
/// 枚举参数值的中文显示名。
/// </summary>
/// <remarks>
/// <para>
/// 参数里存的一律是英文键（<c>trim</c> / <c>foreground</c> / <c>read</c> …）——配置、
/// 动作单元实现都按它工作。界面只负责把它翻译给用户看：
/// 参数对话框的下拉、步骤行摘要都走这里，别在各处再写一份 switch。
/// </para>
/// <para>
/// 同一个键在不同动作单元里含义不同时（比如 <c>add</c> 在列表里是「追加一项」、在计算里是「加法」），
/// 由该参数自己的 <see cref="InputSpec.Labels"/> 覆盖，不要为了迁就一个动作单元去改全局表。
/// </para>
/// </remarks>
internal static class OptionLabels
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        // —— 运行命令：终端 ——
        ["direct"] = "直接运行",
        ["pwsh7"] = "PowerShell 7",
        ["pwsh5"] = "Windows PowerShell",
        ["cmd"] = "命令提示符",
        ["gitbash"] = "Git Bash",
        ["wslbash"] = "WSL Bash",
        ["wt"] = "Windows 终端",

        // —— 进程 ——
        ["exists"] = "是否存在",
        ["list"] = "列出",
        ["kill"] = "结束进程",

        // —— 列表 / 文本：共有 ——
        ["count"] = "统计数量",
        ["sum"] = "求和",
        ["avg"] = "平均值",
        ["get"] = "取指定项",
        ["join"] = "拼成文本",
        ["split"] = "拆成列表",
        ["indexOf"] = "查找位置",
        ["contains"] = "包含",
        ["sort"] = "排序",
        ["unique"] = "去重",
        ["reverse"] = "反转",
        ["add"] = "追加一项",
        ["removeAt"] = "删除指定项",

        // —— 文本处理 ——
        ["trim"] = "去掉首尾空白",
        ["upper"] = "转大写",
        ["lower"] = "转小写",
        ["length"] = "取长度",
        ["stats"] = "统计行列词",
        ["substring"] = "截取",
        ["replace"] = "替换",
        ["startsWith"] = "开头是",
        ["endsWith"] = "结尾是",

        // —— 列表分组 / 时间 ——
        ["group"] = "分组",
        ["chunk"] = "分块",
        ["now"] = "现在",
        ["parse"] = "解析",
        ["diff"] = "求差",

        // —— 打开 / 选择 / 文件操作 ——
        ["file"] = "文件",
        ["folder"] = "文件夹",
        ["url"] = "网址",
        ["openFile"] = "要打开的文件",
        ["saveFile"] = "保存位置",
        ["copy"] = "复制",
        ["move"] = "移动",
        ["delete"] = "删除",
        ["mkdir"] = "新建文件夹",
        ["rename"] = "重命名",
        ["show"] = "在资源管理器中定位",
        ["open"] = "用默认程序打开",

        // —— 列出文件夹 ——
        ["files"] = "只文件",
        ["folders"] = "只文件夹",
        ["both"] = "文件和文件夹",

        // —— 编码 ——
        ["utf8"] = "UTF-8",
        ["utf8bom"] = "UTF-8（带 BOM）",
        ["unicode"] = "UTF-16",
        ["gbk"] = "GBK（中文）",
        ["auto"] = "自动",

        // —— 鼠标 / 点击 ——
        ["move"] = "移动到",
        ["relativeMove"] = "相对移动",
        ["click"] = "单击",
        ["doubleClick"] = "双击",
        ["rightClick"] = "右键单击",
        ["middleClick"] = "中键单击",
        ["wheelUp"] = "向上滚动",
        ["wheelDown"] = "向下滚动",
        ["down"] = "按下",
        ["up"] = "抬起",
        ["drag"] = "拖动",
        ["dragTo"] = "拖动到",

        // —— 屏幕区域 ——
        ["interactive"] = "手动框选",
        ["foreground"] = "前台窗口",
        ["screen"] = "整个屏幕",
        ["rect"] = "固定区域",

        // —— 找图 / 找字的命中顺序与匹配方式 ——
        ["natural"] = "从上到下",
        ["score"] = "相似度从高到低",
        ["exact"] = "完全一致",

        // —— 图片来源（文字识别）——
        ["image"] = "图片",

        // 识别引擎（windows / v6tiny …）不在这里登记：带「识别引擎」的四个动作单元各自挂
        // OcrEngines.Labels，叫法只有 Features/Flow/OcrEngines.cs 一份。

        // —— 图片格式（image.transform）——
        ["png"] = "PNG（保留透明）",
        ["jpg"] = "JPG（有损、体积小）",
        ["bmp"] = "BMP（无压缩）",
        ["webp"] = "WebP（有损、更小）",

        // —— 表格识别（screen.table）——
        ["lines"] = "只认表格线",
        ["cluster"] = "只按文字位置",
        ["tsv"] = "TSV（贴 Excel 分列）",
        ["markdown"] = "Markdown 表格",
        ["csv"] = "CSV（逗号分隔）",
        ["json"] = "JSON（二维数组）",

        // —— 剪贴板 / 发送文本 ——
        ["read"] = "读取剪贴板",
        ["write"] = "写入剪贴板",
        ["type"] = "逐字输入",
        ["paste"] = "粘贴",

        // —— 剪贴板格式（text.clipboard）——
        ["text"] = "纯文本",
        ["html"] = "HTML",
        ["rtf"] = "RTF",

        // —— 系统文件夹（path 的 folder 操作）——
        ["desktop"] = "桌面",
        ["downloads"] = "下载",
        ["documents"] = "文档",
        ["pictures"] = "图片",
        ["music"] = "音乐",
        ["videos"] = "视频",
        ["temp"] = "临时目录",
        ["appdata"] = "漫游数据（AppData）",
        ["localAppData"] = "本地数据（LocalAppData）",
        ["programFiles"] = "程序目录",
        ["programFilesX86"] = "程序目录（32 位）",
        ["startup"] = "启动目录",
        ["userProfile"] = "用户目录",
        ["dataRoot"] = "LTools 数据目录",

        // —— 提示弹窗（ui.toast）——
        ["default"] = "跟随设置",
        ["bottomRight"] = "右下",
        ["bottomLeft"] = "左下",
        ["bottomCenter"] = "底部居中",
        ["topRight"] = "右上",
        ["topLeft"] = "左上",
        ["topCenter"] = "顶部居中",

        // —— 窗口操作 ——
        ["activate"] = "切换到前台",
        ["maximize"] = "最大化",
        ["minimize"] = "最小化",
        ["restore"] = "还原",
        ["resize"] = "调整到指定大小",

        // 条件比较（flow.if / flow.while）——
        // equals / contains / startsWith / endsWith 与文本、数据单元共用，不能删；
        // 显式否定 notEquals / notContains / isNotEmpty / isFalse 保留；found / active 类不再单设标签。
        ["equals"] = "等于",
        ["notEquals"] = "不等于",
        ["notContains"] = "不包含",
        ["regex"] = "匹配正则",
        ["isEmpty"] = "为空",
        ["isNotEmpty"] = "不为空",
        ["greater"] = "大于",
        ["less"] = "小于",
        ["greaterOrEqual"] = "大于等于",
        ["lessOrEqual"] = "小于等于",
        ["isTrue"] = "为真",
        ["isFalse"] = "为假",

        // —— 自动触发：事件类型（docs/triggers.md；表格「触发方式」列用短名）——
        ["window.foreground"] = "窗口切换",
        ["clipboard.change"] = "剪贴板",
        ["file.change"] = "文件",
    };

    /// <summary>键对应的中文名；没有登记就原样返回（不吞掉未知值）。</summary>
    public static string Of(string? value)
    {
        string key = (value ?? "").Trim();
        if (key.Length == 0) return "";
        return Map.TryGetValue(key, out string? label) ? label : key;
    }

    /// <summary>按参数的私有覆盖优先取中文名。</summary>
    public static string For(InputSpec input, string? value)
    {
        string key = (value ?? "").Trim();
        if (key.Length == 0) return "";

        if (input.Labels != null && input.Labels.TryGetValue(key, out string? custom))
            return custom;

        return Of(key);
    }
}
