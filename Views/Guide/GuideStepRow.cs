using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features.Guide;

namespace LTools.Views.Guide;

/// <summary>结果窗里的一行（一步）：标题、类型、截图、可编辑的说明。</summary>
internal sealed class GuideStepRow : INotifyPropertyChanged
{
    public GuideStep Model { get; }

    public GuideStepRow(GuideStep model, string? imagePath)
    {
        Model = model;
        Image = LoadImage(imagePath);
    }

    public string IndexText => $"步骤 {Model.Index}";

    public string KindText => GuideStepKinds.Summary(Model);

    public ImageSource? Image { get; }

    public bool HasImage => Image != null;

    /// <summary>用户补的说明（直接写回 <see cref="Model"/>，窗口的防抖存盘负责落盘）。</summary>
    public string Text
    {
        get => Model.Text;
        set
        {
            if (Model.Text == value) return;
            Model.Text = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>读一张图；文件不在 / 解不开就当作这一步没图（不弹错）。</summary>
    private static ImageSource? LoadImage(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            // 正文里最宽 760：按 2 倍解码够用。4K 截图原尺寸解码既慢又占内存，
            // 而且每帧都要在软件渲染下做高质量缩放（见 docs/wpf.md 5.1）。
            // 先读文件头拿原尺寸：比它大才缩，小图照原尺寸（DecodePixelWidth 会放大）。
            int decodeWidth = 0;
            try
            {
                BitmapFrame probe = BitmapFrame.Create(new Uri(path, UriKind.Absolute),
                    BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                decodeWidth = Math.Min(probe.PixelWidth, 1024);
            }
            catch
            {
                // 读不出尺寸就按原样解
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;   // 读完就放开文件，别一直占着
            if (decodeWidth > 0) bitmap.DecodePixelWidth = decodeWidth;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
