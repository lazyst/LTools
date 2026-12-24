using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace LTools.Core.Share;

/// <summary>
/// 本机「另存为」任务：在目标目录写唯一临时文件，异步大缓冲复制并上报进度；
/// 完成后原子改名到目标；取消或失败删除临时文件。任务不依赖窗口存活。
/// </summary>
internal static class ShareSaveAs
{
    private const int BufferSize = 1024 * 1024;

    /// <summary>启动另存为；<paramref name="error"/> 仅在无法启动时给原因（例如同一目标已有任务）。</summary>
    public static bool TryStart(string sourcePath, string destinationPath, out string error)
    {
        error = "";
        string target;
        try
        {
            target = Path.GetFullPath(destinationPath);
            if (string.IsNullOrEmpty(Path.GetFileName(target)))
            {
                error = "目标路径无效";
                return false;
            }
        }
        catch (Exception ex)
        {
            error = "目标路径无效：" + ex.Message;
            return false;
        }

        long total;
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                error = "源文件不存在";
                return false;
            }
            total = info.Length;
        }
        catch (Exception ex)
        {
            error = "无法读取源文件：" + ex.Message;
            return false;
        }

        string name = Path.GetFileName(target);
        ShareTransferHandle? handle = ShareTransfers.Default.TryStartSaveAs(name, target, total);
        if (handle == null)
        {
            error = "该目标已有另存为任务正在进行";
            return false;
        }

        _ = Task.Run(() => RunAsync(sourcePath, target, name, handle));
        return true;
    }

    private static async Task RunAsync(string source, string target, string name, ShareTransferHandle handle)
    {
        string? temp = null;
        bool moved = false;
        try
        {
            string dir = Path.GetDirectoryName(target) ?? "";
            if (dir.Length == 0) dir = ".";
            Directory.CreateDirectory(dir);
            temp = Path.Combine(dir, "." + Path.GetFileName(target) + ".ltools-save-" + Guid.NewGuid().ToString("N")[..8] + ".tmp");

            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                             FileShare.ReadWrite | FileShare.Delete, BufferSize,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                byte[] buffer = new byte[BufferSize];
                long done = 0;
                handle.Report(0);
                while (true)
                {
                    handle.Token.ThrowIfCancellationRequested();
                    int read = await input.ReadAsync(buffer.AsMemory(), handle.Token).ConfigureAwait(false);
                    if (read <= 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), handle.Token).ConfigureAwait(false);
                    done += read;
                    handle.Report(done);
                }

                await output.FlushAsync(handle.Token).ConfigureAwait(false);
            }

            handle.Token.ThrowIfCancellationRequested();
            bool committed = handle.CompleteWith(() =>
            {
                File.Move(temp!, target, overwrite: true);
                moved = true;
                try { File.SetLastWriteTime(target, File.GetLastWriteTime(source)); }
                catch { /* 时间戳不是关键 */ }
            }, name);

            if (!committed)
            {
                TryDelete(temp);
                ToastService.Show($"已取消另存为：{name}", "另存为", 3200, ToastKind.warning);
                return;
            }

            ToastService.Show($"已另存为：{name}", "另存为", 3600, ToastKind.success,
                onClick: () => RevealInExplorer(target), actionText: "打开所在位置");
        }
        catch (OperationCanceledException)
        {
            if (!moved) TryDelete(temp);
            handle.Cancelled("已取消");
            ToastService.Show($"已取消另存为：{name}", "另存为", 3200, ToastKind.warning);
        }
        catch (Exception ex)
        {
            if (!moved) TryDelete(temp);
            string reason = DescribeError(ex);
            handle.Fail(reason);
            ToastService.Show($"另存为「{name}」失败：{reason}", "另存为", ToastService.LongMs, ToastKind.error);
        }
    }

    private static string DescribeError(Exception ex)
    {
        int code = ex.HResult & 0xFFFF;
        if (ex is IOException && code is 32 or 33)
            return "目标文件正被其他程序占用";
        if (ex is UnauthorizedAccessException || code == 5)
            return "没有写入权限";
        if (ex is DirectoryNotFoundException)
            return "目标目录不存在";
        if (ex is PathTooLongException)
            return "目标路径过长";
        return string.IsNullOrWhiteSpace(ex.Message) ? "写入失败" : ex.Message;
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 清理临时文件失败不覆盖主结果
        }
    }

    private static void RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ToastService.Show("无法打开所在位置：" + ex.Message, "另存为", 3200, ToastKind.error);
        }
    }
}
