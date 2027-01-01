using System;
using System.IO;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Units.Files;

namespace LTools.Features.Units.Tools;

/// <summary>备份模块（<c>ltools.backup</c>）：按备份项导出完整备份。</summary>
public sealed class BackupModuleUnit : IStepUnit
{
    private const string FilePrefix = "LTools-backup-";
    private const string FileExtension = ".ltbak";
    private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

    private static readonly ActionErrorKind[] Failures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.backup",
        Name = "备份",
        Category = "LTools 功能",
        Icon = "backup",
        Description = "按设置页「导出备份」同一份实现导出 .ltbak；默认写到 <数据根>/backups/，同名文件不覆盖",
        Kind = UnitKind.action,
        DefaultOperation = "export",
        Operations = new[]
        {
            new OperationSpec("export", "立即备份", new[] { "path", "workdir", "items", "overwrite" },
                new[] { "path", "size", "text", "time" },
                UnitKind.action, false, Failures, false,
                new[] { "立即备份", "backup export", "backupNow", "导出备份" },
                "按备份项导出 .ltbak（与设置页「导出备份」同一份实现）；items 留空 = 默认项，未知项为 precondition；" +
                "默认写到 <数据根>/backups/，同名不覆盖（勾 overwrite 才替换）",
                "{\"name\":\"导出默认备份\",\"steps\":[{\"unit\":\"ltools.backup\",\"in\":{\"operation\":\"export\"}}]}"),
        },
        Inputs = new[]
        {
            new InputSpec("path", "保存到", ValueKind.text,
                Pickers: PickerKind.variable | PickerKind.folder | PickerKind.clear,
                Description: "留空 = <数据根>\\backups\\LTools-backup-<时间戳>.ltbak；填目录 = 放进去自动命名；填文件名 = 用它",
                SpecialValues: SpecialValueList.Of(("默认目录", "", null))),
            new InputSpec("workdir", "工作目录", ValueKind.text, InputEditor.folder,
                Description: "相对路径的基准；留空 = 数据根", Advanced: true),
            new InputSpec("items", "包含项目", ValueKind.text,
                Description: "逗号分隔的备份项 id，留空 = 默认（core, settings, state, notes, ai, api）；可选：core, settings, guides, state, notes, ai, api, captures, pins"),
            new InputSpec("overwrite", "覆盖同名", ValueKind.@bool, InputEditor.boolean,
                Default: Value.FromBool(false),
                Description: "不勾时已有同名文件就这一步失败", Advanced: true),
        },
        Outputs = new[]
        {
            new OutputSpec("path", "文件", ValueKind.text),
            new OutputSpec("size", "大小", ValueKind.number, Description: "导出的字节数"),
            new OutputSpec("text", "可读大小", ValueKind.text, Description: "如「12.3 MB」"),
            new OutputSpec("time", "时间", ValueKind.text),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = raw.Length == 0 ? Spec.DefaultOperation ?? "" : Spec.Operation(raw)?.Key ?? raw;
        if (op != "export") throw new ActionException($"未知备份操作：{raw}");
        ExecuteExport(ctx, args);
    }

    private static void ExecuteExport(StepContext ctx, StepArgs args)
    {
        string items = args.Text("items").Trim();
        if (!BackupSelection.TryParseCsv(items, out BackupSelection selection, out string? error))
            throw ActionErrors.Precondition(error ?? "未知的备份项");
        if (items.Length == 0) selection = BackupSelection.Default;
        bool overwrite = args.Bool("overwrite");

        string target = args.Text("path").Trim();
        string path;
        if (target.Length == 0)
        {
            Directory.CreateDirectory(AppPaths.BackupsDir);
            path = Path.Combine(AppPaths.BackupsDir,
                FilePrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + FileExtension);
        }
        else
        {
            path = FileText.Resolve(target, args.Text("workdir"));
            if (Directory.Exists(path) || target.EndsWith('\\') || target.EndsWith('/'))
            {
                Directory.CreateDirectory(path);
                path = Path.Combine(path,
                    FilePrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss") + FileExtension);
            }
            else
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
        }

        if (File.Exists(path) && !overwrite)
            throw ActionErrors.Precondition("备份文件已存在（勾「覆盖同名」才替换）：" + path);

        DateTime started = DateTime.Now;
        BackupService.Export(path, selection);
        long size = new FileInfo(path).Length;

        ctx.SetOutput("path", Value.FromText(path));
        ctx.SetOutput("size", Value.FromNumber(size));
        ctx.SetOutput("text", Value.FromText(FormatSize(size)));
        ctx.SetOutput("time", Value.FromText(started.ToString(TimeFormat)));
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024L * 1024) return (bytes / 1024.0).ToString("F1") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("F1") + " MB";
        return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("F2") + " GB";
    }
}
