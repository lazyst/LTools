namespace LTools.Core.Actions;

/// <summary>脚本写变量时记下的一次变化（测试面板「变量变化」页 / 运行回调）。</summary>
public sealed record VariableChange(string Name, Value OldValue, Value NewValue);
