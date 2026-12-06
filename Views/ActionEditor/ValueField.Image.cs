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

        string path = ImageLibrary.Resolve(stored, ResourceRoot);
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
            var bmp = LoadBitmap(path);
            Thumb.Source = bmp;
            ImageName.Text = Path.GetFileName(path);
            ImageName.Foreground = (Brush)FindResource("TextBrush");
            ImageSize.Text = $"{bmp.PixelWidth} × {bmp.PixelHeight}";
        }
        catch
        {
            Thumb.Source = null;
            ImageName.Text = stored;
            ImageName.Foreground = (Brush)FindResource("DangerBrush");
            ImageSize.Text = "读不出来";
        }
    }

    private static BitmapImage LoadBitmap(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        bmp.UriSource = new Uri(Path.GetFullPath(path));
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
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
        ImageLibrary.EnsureDir();
        var dlg = new OpenFileDialog
        {
            Title = "选择图片",
            Filter = "图像|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*",
            InitialDirectory = ImageLibrary.UserDir,
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            // 选图也收进动作的 files/：动作自包含，导出 / 复制 / 删动作都不会漏图。
            SetLiteral(ImageLibrary.ImportActionImage(dlg.FileName, ResourceRoot));
        }
        catch (Exception ex)
        {
            ToastService.Show("导入图片失败：" + ex.Message, "选择图片", ToastService.LongMs, ToastKind.error);
        }
    }

    private void PreviewImage()
    {
        string stored = CurrentText.Trim();
        string path = stored.Length == 0 ? "" : ImageLibrary.Resolve(stored, ResourceRoot);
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
