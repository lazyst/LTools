namespace LTools.Features.Script;

/// <summary><c>lt.Screen.FindText / FindImage</c> 的命中（屏幕物理像素坐标）。</summary>
public sealed record LtHit(string Text, int X, int Y, int Width = 0, int Height = 0, double Score = 0);

/// <summary><c>lt.Window.*</c> 的窗口信息。</summary>
public sealed record LtWindowInfo(string Title, string Exe, bool Found, bool Active = false, long Handle = 0);

/// <summary><c>lt.Window.Style</c> 读回的窗口样式：置顶 / 透明度（0–100）/ 鼠标穿透。</summary>
public sealed record LtWindowStyle(bool Topmost, int Opacity, bool ClickThrough);

/// <summary><c>lt.Apps.*</c> 的进程信息。</summary>
public sealed record LtProcessInfo(string Name, int Pid, bool Found, int Count = 0);

/// <summary><c>lt.Files.Search</c> 的一条命中：文件、行号（从 1 起）与那一行的内容。</summary>
public sealed record LtSearchHit(string File, int Line, string Text);

/// <summary><c>lt.Files.Info</c> 的路径事实；时间与单元输出同一口径（本地时间 yyyy-MM-dd HH:mm:ss）。</summary>
public sealed record LtFileInfo(
    bool Exists,
    bool IsDirectory,
    long Size,
    string Created,
    string Modified,
    string Accessed,
    bool ReadOnly,
    bool Hidden);

/// <summary><c>lt.Actions.Call</c> 的等待结果：状态 + 目标动作声明的输出变量。</summary>
public sealed record LtRunResult(
    bool Done,
    string State,
    string Error,
    IReadOnlyDictionary<string, LTools.Core.Actions.Value> Outputs);

/// <summary><c>lt.Ui.Form</c> 的表单结果：字段值对象 + 用户是否点了确定（取消 / 超时为 false，值为空对象）。</summary>
public sealed record LtFormResult(LTools.Core.Actions.Value Values, bool Found);

/// <summary><c>lt.Notes.List</c> 的一条速记：标题 / 分类 / 时间 / 文件 / 摘要。</summary>
public sealed record LtNoteSummary(string Title, string Category, string Time, string Path, string Snippet);

/// <summary>
/// <c>lt.Notes.Get</c> 读到的整篇：正文与头部事实；找不到时 <c>Found=false</c>、其余为空。
/// </summary>
public sealed record LtNoteContent(
    string Text,
    string Title,
    string Category,
    string Time,
    string Path,
    string Snippet,
    bool Found,
    int Count);
