using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using Microsoft.Win32;

namespace LTools.Views;

/// <summary>
/// 新切到「取值动作单元」时默认选中的那一个：挑最常用、参数最少的，
/// 别让新用户一进来就撞上要填进程名、说明又长的动作单元。
/// </summary>
public partial class ValueField
{
    /// <summary>
    /// 新切到「取值动作单元」时默认选中的动作单元：挑最常用、参数最少的一个，
    /// 别让新用户一进来就撞上「进程」这种要填进程名、说明又长的动作单元。
    /// </summary>
    private static readonly string[] PreferredDefaults =
    {
        "text.selection", "data.time", "input.cursor", "screen.findImage",
    };

    /// <summary>默认取值项（含 operation）：模块单元按操作级 Kind 选 pure 操作，旧式单元回落单元级 Kind。</summary>
    private static UnitCatalogEntry? FirstPureEntry() =>
        UnitCatalog.FirstPureEntry(PreferredDefaults) ?? UnitCatalog.ResolveToken("text.process");

    private static string FirstPureUnit() => FirstPureEntry()?.Spec.Key ?? "text.process";

    /// <summary>默认取值步骤：模块单元带默认 / 选中的 operation 字面量，旧式单元带默认参数。</summary>
    private static Step? FirstPureStep() =>
        FirstPureEntry() is { } entry ? UnitCatalog.BuildStep(entry) : null;

}
