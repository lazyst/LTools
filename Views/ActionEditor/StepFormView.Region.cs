using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Script;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 屏幕框选 / 取点之后回填：区域写进固定区域参数并把配套枚举切过去，
/// 坐标一次填好同组的 X / Y。
/// </summary>
public partial class StepFormView
{
    /// <summary>
    /// 框选完一块区域：先写「固定区域」文本，再把配套枚举（<c>region</c> / <c>mode</c>）切到 <c>rect</c>。
    /// 顺序不能反——枚举一切换就会同步参数并把隐藏行丢掉，那时文本还没写进去。
    /// </summary>
    private void ApplyPickedRegion(Int32Rect area)
    {
        string rect = string.Format(CultureInfo.InvariantCulture,
            "{0},{1},{2},{3}", area.X, area.Y, area.Width, area.Height);

        var rectSpec = _spec.Inputs.FirstOrDefault(i =>
            string.Equals(i.Key, "rect", StringComparison.OrdinalIgnoreCase));
        if (rectSpec == null) return;   // 这个动作单元没有固定区域参数（如「文字识别」）

        if (_rectSetters.TryGetValue(rectSpec.Key, out var setRect)) setRect(rect);

        if (StepSummary.TryGetOptionFor(rectSpec, _spec, out string key, out string value)
            || StepSummary.TryGetVisibleRule(rectSpec, out key, out value))
        {
            if (_enumSetters.TryGetValue(key, out var setEnum))
                setEnum(value);
        }

        OnEdited();
    }

    /// <summary>
    /// 屏幕上取了一次点：一次填好同组的 <c>x</c> / <c>y</c>（没有对应参数时只填当前框），
    /// 用户不必为坐标点两次、也不会点出两个不一样的位置。
    /// </summary>
    private void ApplyPickedPoint(InputSpec source, int x, int y)
    {
        bool wrote = WriteField("x", x);
        wrote |= WriteField("y", y);

        if (!wrote && _fieldSetters.TryGetValue(source.Key, out var self))
            self(x.ToString(CultureInfo.InvariantCulture));

        OnEdited();
    }

    /// <summary>
    /// 屏幕上按住拖了一次：起点写进 <c>x</c> / <c>y</c>，然后按**用户点的是哪一格**分岔——
    /// 从「目标 X / Y」进来的（拖动到）写终点，从「X / Y 偏移」进来的（拖动 / 相对移动）写位移。
    /// 一个「鼠标操作」同时有这两组参数，所以不能按「有没有 toX」判，要看来源。
    /// </summary>
    private void ApplyPickedDrag(InputSpec source, int fromX, int fromY, int toX, int toY)
    {
        WriteField("x", fromX);
        WriteField("y", fromY);

        bool wantsTarget = string.Equals(source.Key, "toX", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(source.Key, "toY", StringComparison.OrdinalIgnoreCase);
        if (wantsTarget)
        {
            WriteField("toX", toX);
            WriteField("toY", toY);
        }
        else
        {
            WriteField("dx", toX - fromX);
            WriteField("dy", toY - fromY);
        }

        OnEdited();
    }

    /// <summary>按参数英文键写一行的文本值；这个动作单元没有那一行（或没有值字段）时返回 false。</summary>
    private bool WriteField(string key, int value)
    {
        var spec = _spec.Inputs.FirstOrDefault(i =>
            string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase));
        if (spec == null || !_fieldSetters.TryGetValue(spec.Key, out var set)) return false;

        set(value.ToString(CultureInfo.InvariantCulture));
        return true;
    }

}
