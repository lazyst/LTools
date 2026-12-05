using System.Text;
using LTools.Core;

namespace LTools.Features.Script;

/// <summary>
/// 给 <c>script.python</c> 准备 <c>ltools</c> helper 模块，并把它追加到 <c>PYTHONPATH</c>。
/// </summary>
/// <remarks>
/// <para>
/// helper 只在缓存目录里落一份源码（可从缓存删除后自动重建），不改用户环境变量，
/// 也不覆盖用户已有的 <c>PYTHONPATH</c>。用户脚本写 <c>from ltools import vars</c> 就能读写变量，
/// 不必手拼 JSON。
/// </para>
/// <para>
/// 缓存目录不可写时返回 null：普通 Python 脚本仍能跑，只是 helper 不可用；不把缓存问题升级成脚本失败。
/// </para>
/// </remarks>
internal static class PythonHelper
{
    private const int FormatVersion = 1;
    private const string ModuleName = "ltools";

    private static readonly object Gate = new();
    private static string? _directory;

    /// <summary>返回包含 <c>ltools/__init__.py</c> 的目录；准备失败返回 null。</summary>
    public static string? EnsureDirectory()
    {
        lock (Gate)
        {
            if (_directory != null && File.Exists(Path.Combine(_directory, ModuleName, "__init__.py")))
                return _directory;

            try
            {
                string dir = Path.Combine(
                    AppPaths.CacheDir, "script", "python-helper", FormatVersion.ToString());
                string moduleDir = Path.Combine(dir, ModuleName);
                Directory.CreateDirectory(moduleDir);
                string path = Path.Combine(moduleDir, "__init__.py");

                bool current = false;
                try
                {
                    current = File.Exists(path)
                              && string.Equals(File.ReadAllText(path, Encoding.UTF8), Source,
                                  StringComparison.Ordinal);
                }
                catch
                {
                    // 读不到按过期处理，下面重写。
                }

                if (!current) WriteAtomic(path, Source);
                _directory = dir;
                return dir;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or ArgumentException or NotSupportedException)
            {
                AppLog.Warn("Action", $"Python helper 准备失败（{ex.Message}）：脚本仍可运行，但没有 ltools 模块");
                return null;
            }
        }
    }

    /// <summary>把 helper 目录放进 <paramref name="environment"/> 的 <c>PYTHONPATH</c>（保留用户已有路径）。</summary>
    public static void ApplyEnvironment(Dictionary<string, string> environment)
    {
        string? dir = EnsureDirectory();
        if (dir == null) return;

        string existing = environment.TryGetValue("PYTHONPATH", out string? value) && value != null
            ? value
            : Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";

        environment["PYTHONPATH"] = existing.Length == 0
            ? dir
            : dir + Path.PathSeparator + existing;
    }

    private static void WriteAtomic(string path, string text)
    {
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // 临时文件删不掉：下次运行会覆盖。
            }
        }
    }

    /// <summary>helper 源码；改 API 时同时升 <see cref="FormatVersion"/>。</summary>
    private const string Source = """
'''LTools script.python 变量 helper。

用法：
    from ltools import vars
    name = vars.get("名字", "")
    vars.set("结果", {"文本": name, "数字": 42})
    vars.flush()
'''
import atexit
import json
import os
import tempfile

_IN = os.environ.get("LTOOLS_VARS_IN") or ""
_OUT = os.environ.get("LTOOLS_VARS_OUT") or ""


class _Vars:
    def __init__(self):
        self._values = None
        self._dirty = False

    def _load(self):
        if self._values is not None:
            return self._values
        values = {}
        if _IN:
            try:
                with open(_IN, "r", encoding="utf-8") as handle:
                    text = handle.read()
                if text.strip():
                    parsed = json.loads(text)
                    if isinstance(parsed, dict):
                        values = parsed
            except (OSError, ValueError):
                values = {}
        self._values = values
        return values

    def get(self, name, default=None):
        '''读一个变量；不存在返回 default。'''
        return self._load().get(str(name), default)

    def set(self, name, value):
        '''写一个变量（文本 / 数字 / 布尔 / 列表 / 对象 / null）；值必须能 JSON 序列化。'''
        key = str(name).strip()
        if not key:
            raise ValueError("ltools.vars.set: 变量名不能为空")
        try:
            json.dumps(value, ensure_ascii=False, allow_nan=False)
        except (TypeError, ValueError) as exc:
            raise TypeError(f"ltools.vars.set({key!r}): 值必须能 JSON 序列化：{exc}") from exc
        self._load()[key] = value
        self._dirty = True

    def list(self):
        '''当前变量名列表。'''
        return sorted(self._load().keys())

    def items(self):
        '''当前变量的一份字典副本。'''
        return dict(self._load())

    def flush(self):
        '''把当前值原子写入 out.json；best-effort，失败返回 False。'''
        if not _OUT or not self._dirty:
            return False
        values = self._load()
        folder = os.path.dirname(_OUT) or "."
        handle, temp = tempfile.mkstemp(prefix=".ltools-out-", suffix=".json", dir=folder)
        try:
            with os.fdopen(handle, "w", encoding="utf-8", newline="\n") as stream:
                json.dump(values, stream, ensure_ascii=False, allow_nan=False, separators=(",", ":"))
            os.replace(temp, _OUT)
            self._dirty = False
            return True
        except Exception:
            try:
                os.unlink(temp)
            except OSError:
                pass
            return False


vars = _Vars()
atexit.register(vars.flush)
""";
}
