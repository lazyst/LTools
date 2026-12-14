using LTools.Core.Actions;
using LTools.Features.Units.Apps;
using LTools.Features.Units.Browser;
using LTools.Features.Units.Data;
using LTools.Features.Units.Files;
using LTools.Features.Units.Input;
using LTools.Features.Units.Screen;
using LTools.Features.Units.Script;
using LTools.Features.Units.SystemUnits;
using LTools.Features.Units.Text;
using LTools.Features.Units.Tools;
using LTools.Features.Units.Ui;
using LTools.Features.Units.Web;
using LTools.Features.Units.Windows;

namespace LTools.Features.Units;

/// <summary>
/// 随程序分发的动作单元注册入口。
/// </summary>
/// <remarks>
/// 新增动作单元只需在这里加一行 <c>registry.Register(new XxxUnit())</c>。
/// 流程动作单元（if / 循环 / 赋值…）由 <see cref="LTools.Core.Actions.FlowUnits"/> 注册。
/// </remarks>
public static class BuiltInUnits
{
    public static void RegisterAll(StepRegistry registry)
    {
        // 运行原语：启动 / 等待 / 停止另一个运行（异步在运行层，不在引擎里）。
        registry.Register(new RunUnits.RunStartUnit());
        registry.Register(new RunUnits.RunWaitUnit());
        registry.Register(new RunUnits.RunStopUnit());
        registry.Register(new RunUnits.RunParallelUnit());

        // —— 界面 / 文本 ——
        registry.Register(new ToastUnit());
        registry.Register(new UserInputUnit());
        registry.Register(new FormUnit());
        registry.Register(new UserXamlUnit());
        registry.Register(new ConfirmUnit());
        registry.Register(new SelectUnit());
        registry.Register(new SelectManyUnit());
        registry.Register(new TextWindowUnit());
        registry.Register(new ProgressUnit());
        registry.Register(new UiaUnit());
        registry.Register(new PlaySoundUnit());
        registry.Register(new RegistryUnit());
        registry.Register(new ClipboardUnit());
        registry.Register(new ClipboardHistoryUnit());
        registry.Register(new ClipboardClearUnit());
        registry.Register(new SelectionUnit());
        registry.Register(new SendTextUnit());
        registry.Register(new ProcessTextUnit());
        registry.Register(new RegexUnit());
        registry.Register(new InitialsUnit());
        registry.Register(new TranslateUnit());
        registry.Register(new EncodeUnit());
        registry.Register(new HashUnit());

        // —— 文件 ——
        registry.Register(new OpenFileUnit());
        registry.Register(new SelectFileUnit());
        registry.Register(new ReadFileUnit());
        registry.Register(new WriteFileUnit());
        registry.Register(new FileOperationUnit());
        registry.Register(new PathInfoUnit());
        registry.Register(new FileInfoUnit());
        registry.Register(new SearchContentUnit());
        registry.Register(new PathPartsUnit());
        registry.Register(new ZipUnit());
        registry.Register(new ListFolderUnit());
        registry.Register(new ExplorerUnit());
        registry.Register(new ClipboardFilesUnit());
        registry.Register(new ClipboardImageUnit());
        registry.Register(new FileSelectionUnit());
        registry.Register(new ExplorerPathUnit());
        registry.Register(new TempPathUnit());
        registry.Register(new FolderPathUnit());
        registry.Register(new ImageInfoUnit());
        registry.Register(new FileHashUnit());

        // —— 程序 ——
        registry.Register(new LaunchAppUnit());
        registry.Register(new RunCommandUnit());
        registry.Register(new ProcessUnit());
        registry.Register(new ProcessListUnit());
        registry.Register(new LogUnit());

        // —— 脚本 ——
        registry.Register(new AhkScriptUnit());
        registry.Register(new CSharpScriptUnit());
        registry.Register(new ScriptActionUnit());
        registry.Register(new AssemblyScriptUnit());
        registry.Register(new DotNetScriptUnit());
        registry.Register(new PythonScriptUnit());
        registry.Register(new PowerShellScriptUnit());

        // —— 输入 ——
        registry.Register(new SendKeysUnit());
        registry.Register(new WaitKeyUnit());
        registry.Register(new KeyStateUnit());
        registry.Register(new WaitClipboardUnit());
        registry.Register(new MouseUnit());
        registry.Register(new CursorUnit());
        registry.Register(new ClickTextUnit());
        registry.Register(new ClickImageUnit());
        registry.Register(new MacroUnit());

        // —— 窗口 ——
        registry.Register(new FindWindowUnit());
        registry.Register(new ListWindowsUnit());
        registry.Register(new WindowWaitUnit());
        registry.Register(new ForegroundWindowUnit());
        registry.Register(new OperateWindowUnit());
        registry.Register(new StyleWindowUnit());
        registry.Register(new MessageUnit());

        // —— 屏幕 ——
        registry.Register(new CaptureScreenUnit());
        registry.Register(new CaptureWindowUnit());
        registry.Register(new ScreenInfoUnit());
        registry.Register(new PickPointUnit());
        registry.Register(new PickColorUnit());
        registry.Register(new FindImageUnit());
        registry.Register(new OcrUnit());
        registry.Register(new TableUnit());
        registry.Register(new FindTextUnit());
        registry.Register(new FindColorUnit());
        registry.Register(new WaitChangeUnit());
        registry.Register(new PixelUnit());
        registry.Register(new ImageTransformUnit());
        registry.Register(new ImageComposeUnit());
        registry.Register(new ImageCropUnit());
        registry.Register(new ImagePrintUnit());
        registry.Register(new QrCodeGenUnit());
        registry.Register(new QrCodeReadUnit());

        // —— 数据 ——
        registry.Register(new ListUnit());
        registry.Register(new JsonUnit());
        registry.Register(new JsonEncodeUnit());
        registry.Register(new DictUnit());
        registry.Register(new ColorUnit());
        registry.Register(new CalcUnit());
        registry.Register(new NumberUnit());
        registry.Register(new CryptoEncryptUnit());
        registry.Register(new CryptoDecryptUnit());
        registry.Register(new TimeUnit());
        registry.Register(new RandomUnit());
        registry.Register(new StateSetUnit());
        registry.Register(new StateGetUnit());
        registry.Register(new LastErrorUnit());
        registry.Register(new LastErrorStepUnit());

        // —— 网络 ——
        registry.Register(new OpenUrlUnit());
        registry.Register(new WebRequestUnit());
        registry.Register(new WebDownloadUnit());
        registry.Register(new HttpServerUnit());
        registry.Register(new HtmlUnit());

        // —— 浏览器 ——
        registry.Register(new BrowserStatusUnit());
        registry.Register(new BrowserAttachUnit());
        registry.Register(new BrowserOpenUnit());
        registry.Register(new BrowserNewWindowUnit());
        registry.Register(new BrowserClickUnit());
        registry.Register(new BrowserTypeUnit());
        registry.Register(new BrowserPressUnit());
        registry.Register(new BrowserHoverUnit());
        registry.Register(new BrowserSelectUnit());
        registry.Register(new BrowserCheckUnit());
        registry.Register(new BrowserFocusUnit());
        registry.Register(new BrowserScrollUnit());
        registry.Register(new BrowserWaitUnit());
        registry.Register(new BrowserGetTextUnit());
        registry.Register(new BrowserGetValueUnit());
        registry.Register(new BrowserGetAttributeUnit());
        registry.Register(new BrowserGetCountUnit());
        registry.Register(new BrowserGetHtmlUnit());
        registry.Register(new BrowserListTabsUnit());
        registry.Register(new BrowserActivateTabUnit());
        registry.Register(new BrowserReloadUnit());
        registry.Register(new BrowserBackUnit());
        registry.Register(new BrowserScriptUnit());
        registry.Register(new BrowserCloseTabUnit());
        registry.Register(new BrowserCloseUnit());

        // —— 浏览器 · 进阶 ——
        registry.Register(new BrowserScreenshotUnit());
        registry.Register(new BrowserUploadUnit());
        registry.Register(new BrowserDownloadUnit());
        registry.Register(new BrowserGetCookiesUnit());
        registry.Register(new BrowserSetCookieUnit());
        registry.Register(new BrowserDeleteCookiesUnit());
        registry.Register(new BrowserPickUnit());
        registry.Register(new BrowserExtractListUnit());
        registry.Register(new BrowserFillFormUnit());
        registry.Register(new BrowserWaitResponseUnit());

        // —— LTools 功能：速记（读 / 写 / 列 / 取 / 打开 / 改 / 替换 / 删） ——
        registry.Register(new NoteReadUnit());
        registry.Register(new NoteWriteUnit());
        registry.Register(new NoteListUnit());
        registry.Register(new NoteGetUnit());
        registry.Register(new NoteOpenUnit());
        registry.Register(new NoteMoveUnit());
        registry.Register(new NoteReplaceUnit());
        registry.Register(new NoteDeleteUnit());

        // —— LTools 功能：局域网共享 ——
        registry.Register(new ShareStatusUnit());
        registry.Register(new ShareToggleUnit());
        registry.Register(new ShareSendFilesUnit());
        registry.Register(new ShareSendTextUnit());
        registry.Register(new ShareListUnit());
        registry.Register(new ShareRemoveUnit());
        registry.Register(new ShareWaitIncomingUnit());
        registry.Register(new ShareConfigureUnit());

        // —— LTools 功能：面板 / 暂存区 ——
        registry.Register(new PanelOpenUnit());
        registry.Register(new PanelCloseUnit());
        registry.Register(new StashListUnit());
        registry.Register(new StashRunUnit());

        // —— LTools 功能：备份 ——
        registry.Register(new BackupNowUnit());

        // —— LTools 功能：贴图 ——
        registry.Register(new PinImageUnit());
    }
}
