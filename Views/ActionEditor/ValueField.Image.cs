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
/// 图片参数：缩略图 + 「点这里框选 / 换图」那一行，以及框选 / 换图 / 预览三个入口。
/// 粘贴与拖入在 <see cref="ValueField"/> 的 <c>ValueField.ImagePaste.cs</c>，落盘规则相同。
/// </summary>
public partial class ValueField
{
    private void UpdateImage()
    {
        string stored = CurrentText.Trim();
        if (stored.Length == 0)
        {
            Thumb.Source = null;
            ImageName.Text = "无图";
            ImageName.Foreground = (Brush)FindResource("HintTextBrush");
            ImageSize.Text = "点这里框选 / 换图，或粘贴、拖入图片";
            return;
        }

        string path = ImageLibrary.Resolve(ActionVariables.Expand(stored, ResourceRoot), ResourceRoot);
        if (!File.Exists(path))
        {
            Thumb.Source = null;
            ImageName.Text = stored;
            ImageName.Foreground = (Brush)FindResource("DangerBrush");
            ImageSize.Text = "文件不存在";
            return;
        }

        try
        {
            // 缩略图只要 24px 框那么大：4K 截图原尺寸解码既慢又占内存（参数表单每次重建都读一遍）。
            var bmp = LoadBitmap(path, 128);
            Thumb.Source = bmp;
            ImageName.Text = Path.GetFileName(path);
            ImageName.Foreground = (Brush)FindResource("TextBrush");
            (int width, int height) = ImagePixelSize(path);
            ImageSize.Text = width > 0
                ? $"{width} × {height}"
                : $"{bmp.PixelWidth} × {bmp.PixelHeight}";
        }
        catch
        {
            Thumb.Source = null;
            ImageName.Text = stored;
            ImageName.Foreground = (Brush)FindResource("DangerBrush");
            ImageSize.Text = "读不出来";
        }
    }

    private static BitmapImage LoadBitmap(string path, int decodeWidth = 0)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
        bmp.UriSource = new Uri(Path.GetFullPath(path));
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    /// <summary>只读文件头拿原始像素尺寸（不解像素）；读不出来返回 0。</summary>
    private static (int Width, int Height) ImagePixelSize(string path)
    {
        try
        {
            BitmapFrame frame = BitmapFrame.Create(new Uri(Path.GetFullPath(path)),
                BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch
        {
            return (0, 0);
        }
    }

    private void Image_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenMenu();
    }

    private void CaptureImage()
    {
        var window = Window.GetWindow(this);
        if (!ScreenPicker.TryPickRegion(window, out _, out var image)) return;

        try
        {
            // 模板图落进动作自己的 files/（草稿落 staging/<id>/files），引用写 files/shot-….png；
            // 这样图片跟着动作走，不会再被共享目录按引用回收掉，导出 / 复制也带得上。
            string stored = ImageLibrary.SaveActionImage(image, ResourceRoot, "shot");
            SetLiteral(stored);

            // 只取图：搜索区域是另一个参数，绝不顺手改它（框选模板图 ≠ 限定搜索区域）。
            // 想「只在这块里找」就单独去「区域」那一条框一次。
        }
        catch (Exception ex)
        {
            ConfirmDialog.Info(window, "框选截图", "保存模板图失败：" + ex.Message);
        }
    }

    private void PickImageFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择图片",
            Filter = "图像|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*",
            InitialDirectory = ResourceStartDir(),
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            // 选图收进动作的 files/：动作自包含，导出 / 复制 / 删动作都不会漏图。
            SetLiteral(ImageLibrary.ImportActionImage(dlg.FileName, ResourceRoot));
        }
        catch (Exception ex)
        {
            ToastService.Show("导入图片失败：" + ex.Message, "选择图片", ToastService.LongMs, ToastKind.error);
        }
    }

    /// <summary>
    /// 只引用、不复制：把用户资源目录里的图片写成 <c>${__resources}/…</c>。
    /// <c>resources/</c> 归用户自己管，LTools 不往里拷文件；选到目录外的文件就按原路径引用。
    /// </summary>
    private void ReferenceResourceImage()
    {
        string root = ImageLibrary.ResourcesDir;
        bool hasRoot = Directory.Exists(root);
        if (!hasRoot)
        {
            ToastService.Show("还没有资源目录：先建一个，把素材放进去再引用", "引用资源目录",
                ToastService.LongMs, ToastKind.warning,
                onClick: ResourceDir.OpenInExplorer, actionText: "打开目录");
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = "从资源目录引用图片",
            Filter = "图像|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*",
            InitialDirectory = root,
        };
        if (dlg.ShowDialog() != true) return;

        string picked = Path.GetFullPath(dlg.FileName);
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (picked.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            string relative = Path.GetRelativePath(root, picked).Replace('\\', '/');
            SetLiteral(ActionVariables.Template(ActionVariables.Resources) + "/" + relative);
            return;
        }

        // 目录外的文件按原路径引用（不复制）；换机器 / 备份后可能找不到，交给用户自己判断。
        SetLiteral(ImageLibrary.ToStoredPath(picked, ResourceRoot));
        ToastService.Show("引用的是资源目录外的文件，换机器或恢复备份后可能找不到", "引用图片",
            ToastService.LongMs, ToastKind.warning);
    }

    /// <summary>文件对话框的起始位置：资源目录（没有就图片文件夹）。</summary>
    private static string ResourceStartDir()
    {
        string root = ImageLibrary.ResourcesDir;
        if (Directory.Exists(root)) return root;
        return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    }

    private void PreviewImage()
    {
        string stored = CurrentText.Trim();
        string path = stored.Length == 0
            ? ""
            : ImageLibrary.Resolve(ActionVariables.Expand(stored, ResourceRoot), ResourceRoot);
        if (!File.Exists(path))
        {
            ToastService.Show("没有可预览的图片", "参数", 2500, ToastKind.warning);
            return;
        }

        try
        {
            ImagePreview.Show(Window.GetWindow(this), LoadBitmap(path), Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            ToastService.Show("预览失败：" + ex.Message, "参数", ToastService.LongMs, ToastKind.error);
        }
    }

}
