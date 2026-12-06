using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Native;

namespace LTools.Views;

/// <summary>
/// 图片参数的另外两条入口：粘贴（含 Win+V 历史）与拖入图片文件。
/// </summary>
/// <remarks>
/// <para>
/// Win+V 面板没有可调用的接口：点某个条目后系统把内容放回剪贴板，再向焦点窗口发一次粘贴。
/// 所以输入框有焦点、我们接管这次粘贴，就已经覆盖了历史条目里的图片与图片文件，
/// 不需要额外的系统 API。
/// </para>
/// <para>
/// 落盘规则与「框选 / 换图」一致：收进动作的 <c>files/</c>（草稿是 <c>staging/&lt;id&gt;/files</c>），
/// 引用写 <c>files/…</c>。剪贴板里同时有文件与位图时**用文件**（保留原格式与文件名），
/// 纯文本不拦截，交给输入框照常粘贴。
/// </para>
/// </remarks>
public partial class ValueField
{
    /// <summary>能当模板图收进来的扩展名，与「换图」对话框的筛选一致。</summary>
    private static readonly string[] ImagePasteExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif"];

    /// <summary>挂过粘贴 / 拖入事件没有：同一个控件可能先当文本框、后换成图片参数。</summary>
    private bool _imageEntryAttached;

    private bool ImageSpec => _spec?.Editor == InputEditor.image;

    /// <summary>只对图片参数挂粘贴与拖入；别的参数保持输入框原样。</summary>
    private void AttachImageEntry()
    {
        if (_imageEntryAttached || !ImageSpec) return;
        _imageEntryAttached = true;

        DataObject.AddPastingHandler(Box, OnImagePasting);
        Box.PreviewKeyDown += OnImagePasteKeyDown;

        foreach (UIElement host in new UIElement[] { Box, ThumbPanel })
        {
            host.AllowDrop = true;
            host.DragOver += OnImageDragOver;
            host.Drop += OnImageDrop;
        }
    }

    /// <summary>参数类型变了就摘掉，别让普通文本框吞掉一次正常的文本粘贴。</summary>
    private void DetachImageEntry()
    {
        if (!_imageEntryAttached) return;
        _imageEntryAttached = false;

        DataObject.RemovePastingHandler(Box, OnImagePasting);
        Box.PreviewKeyDown -= OnImagePasteKeyDown;

        foreach (UIElement host in new UIElement[] { Box, ThumbPanel })
        {
            host.AllowDrop = false;
            host.DragOver -= OnImageDragOver;
            host.Drop -= OnImageDrop;
        }
    }

    // ============ 粘贴 ============

    /// <summary>
    /// Ctrl+V 先于 TextBox 的粘贴命令到：这里接管位图 / 图片文件，纯文本放行。
    /// Ctrl+Shift+V（按文本粘贴）不接管。
    /// </summary>
    private void OnImagePasteKeyDown(object sender, KeyEventArgs e)
    {
        if (!ImageSpec || e.Key != Key.V) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;

        if (TryPasteImage()) e.Handled = true;
    }

    /// <summary>
    /// 右键菜单、Shift+Insert，以及 Win+V 点条目后系统送来的粘贴（没有对应按键）都从这里进。
    /// </summary>
    private void OnImagePasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!ImageSpec) return;
        if (TryPasteImage()) e.CancelCommand();
    }

    /// <summary>来源菜单里的「粘贴图片」：与 Ctrl+V 同一条路径，剪贴板没图时明说一句。</summary>
    private void PasteImage()
    {
        if (!TryPasteImage())
            ToastService.Show("剪贴板里没有图片", "粘贴图片", 2500, ToastKind.warning);
    }

    /// <summary>
    /// 剪贴板里是图片文件或位图就收进动作并写回参数。
    /// </summary>
    /// <returns>
    /// <c>true</c> = 这次粘贴已经处理（含「不是图片，拦下来提示」）；
    /// <c>false</c> = 剪贴板里没有图片，交给输入框按文本粘贴。
    /// </returns>
    private bool TryPasteImage()
    {
        if (!ImageSpec) return false;
        if (BoundImageBlocks()) return true;

        // 文件优先：能保留原格式与文件名（jpg / gif 不被转成 png）。
        if (NativeClipboard.TryGetFileList(out var files) && files.Count > 0)
        {
            var images = files.Where(IsImageFile).ToList();
            if (images.Count == 0)
            {
                ToastService.Show("剪贴板里不是图片文件", "粘贴图片", 2500, ToastKind.warning);
                return true;   // 拦下：路径当文本粘进图片参数没有意义
            }

            if (images.Count > 1)
                ToastService.Show($"已粘贴第 1 张（共 {images.Count} 张）", "粘贴图片", 2500, ToastKind.info);

            return PasteFile(images[0]);
        }

        if (!NativeClipboard.TryGetImage(out var bitmap) || bitmap == null) return false;

        // 纯位图（Win+V 里的截图、网页「复制图片」、画图）：统一存成 png。
        return PasteBitmap(bitmap);
    }

    // ============ 拖入 ============

    private void OnImageDragOver(object sender, DragEventArgs e)
    {
        if (!ImageSpec || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnImageDrop(object sender, DragEventArgs e)
    {
        if (!ImageSpec) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;

        e.Handled = true;
        if (BoundImageBlocks()) return;

        var images = paths.Where(IsImageFile).ToList();
        if (images.Count == 0)
        {
            ToastService.Show("拖进来的不是图片文件", "拖入图片", 2500, ToastKind.warning);
            return;
        }

        if (images.Count > 1)
            ToastService.Show($"已拖入第 1 张（共 {images.Count} 张）", "拖入图片", 2500, ToastKind.info);

        if (PasteFile(images[0]))
            FocusEditor();
    }

    // ============ 共用 ============

    /// <summary>图片文件收进动作目录（失败说一句，别静默什么都不发）。</summary>
    private bool PasteFile(string sourcePath)
    {
        try
        {
            return ReplaceWithImage(ImageLibrary.ImportActionImage(sourcePath, ResourceRoot));
        }
        catch (Exception ex)
        {
            ToastService.Show("图片没能存进动作目录：" + ex.Message, "图片参数",
                ToastService.LongMs, ToastKind.error);
            return true;   // 已经处理（失败也算），别再让输入框粘一段路径
        }
    }

    /// <summary>位图存成动作目录里的 png（文件名相机 / 网页给不了格式，统一 png）。</summary>
    private bool PasteBitmap(System.Windows.Media.Imaging.BitmapSource image)
    {
        try
        {
            return ReplaceWithImage(ImageLibrary.SaveActionImage(image, ResourceRoot, "paste"));
        }
        catch (Exception ex)
        {
            ToastService.Show("粘贴图片失败：" + ex.Message, "图片参数",
                ToastService.LongMs, ToastKind.error);
            return true;
        }
    }

    /// <summary>参数已经绑定 <c>${变量}</c> 时不静默覆盖成图片：先说清楚要清掉引用。</summary>
    private bool BoundImageBlocks()
    {
        if (_boundVariable == null) return false;

        ToastService.Show("这个参数正绑定变量，先清除变量引用再换图片", "图片参数",
            ToastService.LongMs, ToastKind.warning);
        return true;
    }

    /// <summary>把落好盘 / 引用好的路径写回参数；空路径 = 没存成，说一句别静默失败。</summary>
    private bool ReplaceWithImage(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            ToastService.Show("图片没能存进动作目录，换一张再试", "图片参数",
                ToastService.LongMs, ToastKind.error);
            return false;
        }

        SetLiteral(stored);
        return true;
    }

    private static bool IsImageFile(string path) =>
        ImagePasteExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
