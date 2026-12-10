namespace LTools.Features.Script;

/// <summary><c>lt.Screen.FindText / FindImage</c> 的命中（屏幕物理像素坐标）。</summary>
public sealed record LtHit(string Text, int X, int Y, int Width = 0, int Height = 0, double Score = 0);

/// <summary><c>lt.Window.*</c> 的窗口信息。</summary>
public sealed record LtWindowInfo(string Title, string Exe, bool Found, bool Active = false, long Handle = 0);

/// <summary><c>lt.Apps.*</c> 的进程信息。</summary>
public sealed record LtProcessInfo(string Name, int Pid, bool Found, int Count = 0);

/// <summary><c>lt.Actions.Call</c> 的等待结果：状态 + 目标动作声明的输出变量。</summary>
public sealed record LtRunResult(
    bool Done,
    string State,
    string Error,
    IReadOnlyDictionary<string, LTools.Core.Actions.Value> Outputs);
