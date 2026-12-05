using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibreBooth.App.Infrastructure;
using LibreBooth.Core.Design;
using LibreBooth.Core.Layouts;
using SkiaSharp;

namespace LibreBooth.App.Admin;

/// <summary>
/// Outil « Ajuster l'image », depuis la 3.4.0. Deux usages :
/// <list type="bullet">
/// <item>cadrage d'un fond ou de l'image d'accueil dans un cadre de taille fixe (zoom, déplacement à la souris, flou
/// autour quand on dézoome) ;</item>
/// <item>rognage libre du logo, avec un rectangle à poignées.</item>
/// </list>
/// Rotation, miroir et effet dans les deux cas. L'aperçu est dessiné par <see cref="ImageAdjuster"/>, comme le fichier
/// final : ce qu'on voit est ce qui sera enregistré.
/// </summary>
public partial class ImageAdjustWindow : Window
{
    private const int PreviewMaxWidth = 1000;
    private const int PreviewMaxHeight = 760;
    /// <summary>Côté de l'image décodée pour l'aperçu : assez pour zoomer, assez petit pour rester fluide.</summary>
    private const int PreviewSourceSide = 2000;
    /// <summary>En dessous, l'image est trop agrandie : avertissement (même seuil que l'import, 60 %).</summary>
    private const double SharpnessLimit = 0.6;
    private const int SmallLogoSide = 300;

    private readonly SKBitmap _source;
    private readonly int _sourceWidth;
    private readonly int _sourceHeight;
    private readonly bool _crop;
    private readonly int _frameWidth;
    private readonly int _frameHeight;
    private readonly bool _screen;
    private readonly int _previewWidth;
    private readonly int _previewHeight;
    private ImageAdjustment _adjust;
    private WriteableBitmap? _preview;
    private bool _renderPending;
    private bool _loading;

    private Point? _dragStart;
    private ImageAdjustment? _dragFrom;
    private Rect _imageRect;

    private ImageAdjustWindow(string title, string sourcePath, ImageAdjustment start, bool crop, int frameWidth, int frameHeight,
        LayoutDefinition? guide, bool screen)
    {
        InitializeComponent();
        AdminTheme.Attach(this);
        _crop = crop;
        _frameWidth = frameWidth;
        _frameHeight = frameHeight;
        _screen = screen;
        _adjust = start.Clone().Normalize();

        using (var codec = SKCodec.Create(sourcePath))
        {
            var swap = codec?.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            _sourceWidth = codec == null ? 0 : swap ? codec.Info.Height : codec.Info.Width;
            _sourceHeight = codec == null ? 0 : swap ? codec.Info.Width : codec.Info.Height;
        }
        _source = LoadPreviewSource(sourcePath);

        Title = title;
        TitleText.Text = title;
        SourceInfoText.Text = $"Image d'origine : {_sourceWidth} × {_sourceHeight} px."
                              + (crop ? "" : $" {(screen ? "Écran" : "Format")} : {frameWidth} × {frameHeight} px.");

        if (crop)
        {
            HintText.Text = "Tirez les coins du cadre blanc pour rogner le logo, ou faites glisser le cadre. Ce qui est en dehors ne sera pas gardé.";
            FrameHost.Visibility = Visibility.Collapsed;
            CropHost.Visibility = Visibility.Visible;
            ZoomPanel.Visibility = Visibility.Collapsed;
            CropPanel.Visibility = Visibility.Visible;
        }
        else
        {
            HintText.Text = "Faites glisser l'image pour la déplacer, molette ou curseur pour zoomer. Ce que vous voyez est exactement ce qui sera enregistré."
                            + " Si l'image ne couvre plus tout le cadre, le reste reçoit la même image, floutée.";
            var scale = Math.Min(1.0, Math.Min((double)PreviewMaxWidth / frameWidth, (double)PreviewMaxHeight / frameHeight));
            _previewWidth = Math.Max(1, (int)Math.Round(frameWidth * scale));
            _previewHeight = Math.Max(1, (int)Math.Round(frameHeight * scale));
            ZoomSlider.Minimum = Math.Log(ImageAdjustment.MinZoom);
            ZoomSlider.Maximum = Math.Log(ImageAdjustment.MaxZoom);
            if (guide != null)
            {
                using var overlay = DesignGuide.Render(guide, overlay: true);
                using var data = overlay.Encode(SKEncodedImageFormat.Png, 100);
                GuideImage.Source = ImageLoader.FromBytes(data.ToArray());
            }
            else
            {
                GuideCheck.Visibility = Visibility.Collapsed;
            }
        }

        ShowControls();
        Closed += (_, _) => _source.Dispose();
        Loaded += (_, _) => Redraw();
    }

    /// <summary>Résultat : les réglages validés, ou null (Annuler).</summary>
    public ImageAdjustment? Result { get; private set; }

    /// <summary>
    /// Cadrage d'une image dans un cadre de <paramref name="width"/> × <paramref name="height"/> (fond d'un format, ou
    /// écran d'accueil avec <paramref name="screen"/>). <paramref name="guide"/> : zones photo et textes à superposer.
    /// Null si l'opérateur annule.
    /// </summary>
    public static ImageAdjustment? AdjustFrame(Window? owner, string title, string sourcePath, ImageAdjustment start, int width, int height,
        LayoutDefinition? guide, bool screen = false)
    {
        var window = new ImageAdjustWindow(title, sourcePath, start, crop: false, width, height, guide, screen) { Owner = owner };
        return window.ShowDialog() == true ? window.Result : null;
    }

    /// <summary>Rognage libre (logo). Null si l'opérateur annule.</summary>
    public static ImageAdjustment? AdjustCrop(Window? owner, string title, string sourcePath, ImageAdjustment start)
    {
        var window = new ImageAdjustWindow(title, sourcePath, start, crop: true, 0, 0, null, screen: false) { Owner = owner };
        return window.ShowDialog() == true ? window.Result : null;
    }

    private static SKBitmap LoadPreviewSource(string path)
    {
        var bitmap = LayoutCompositor.LoadOriented(path, PreviewSourceSide, PreviewSourceSide, 0)
                     ?? throw new InvalidDataException("Cette image n'est pas lisible (PNG ou JPG attendu).");
        var scale = Math.Min(1f, (float)PreviewSourceSide / Math.Max(bitmap.Width, bitmap.Height));
        if (scale >= 0.999f) return bitmap;
        var info = new SKImageInfo(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)), SKColorType.Rgba8888, SKAlphaType.Premul);
        var smaller = bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        bitmap.Dispose();
        return smaller ?? throw new InvalidOperationException("Mémoire insuffisante.");
    }

    // ================================================================ Affichage

    /// <summary>Met les contrôles (zoom, effet) aux valeurs des réglages, sans redessiner à chaque changement.</summary>
    private void ShowControls()
    {
        _loading = true;
        ZoomSlider.Value = Math.Log(_adjust.Zoom);
        ZoomText.Text = $"{_adjust.Zoom * 100:0} %";
        EffectNone.IsChecked = _adjust.Effect == ImageEffect.None;
        EffectBw.IsChecked = _adjust.Effect == ImageEffect.BlackAndWhite;
        EffectSepia.IsChecked = _adjust.Effect == ImageEffect.Sepia;
        _loading = false;
        ShowSharpness();
    }

    private void ShowSharpness()
    {
        string? warning = null;
        if (_crop)
        {
            var (width, height) = ImageAdjuster.OrientedSize(_sourceWidth, _sourceHeight, _adjust);
            var keptWidth = (int)Math.Round(width * _adjust.CropWidth);
            var keptHeight = (int)Math.Round(height * _adjust.CropHeight);
            if (Math.Max(keptWidth, keptHeight) < SmallLogoSide)
            {
                warning = $"Partie gardée petite ({keptWidth} × {keptHeight} px) : le logo risque d'être flou à l'impression.";
            }
        }
        else if (ImageAdjuster.Sharpness(_sourceWidth, _sourceHeight, _adjust, _frameWidth, _frameHeight) < SharpnessLimit)
        {
            warning = _screen
                ? "Image très agrandie : elle risque d'être floue sur l'écran d'accueil."
                : "Image très agrandie : elle risque d'être floue à l'impression.";
        }
        SharpnessWarning.Visibility = warning == null ? Visibility.Collapsed : Visibility.Visible;
        SharpnessText.Text = warning ?? "";
    }

    /// <summary>Redessine l'aperçu au prochain passage de l'interface (un seul dessin pour plusieurs mouvements de souris).</summary>
    private void Redraw()
    {
        if (_renderPending) return;
        _renderPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _renderPending = false;
            if (_crop) RenderCrop();
            else RenderFrame();
        });
    }

    private void RenderFrame()
    {
        _preview ??= new WriteableBitmap(_previewWidth, _previewHeight, 96, 96, PixelFormats.Pbgra32, null);
        _preview.Lock();
        try
        {
            var info = new SKImageInfo(_previewWidth, _previewHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, _preview.BackBuffer, _preview.BackBufferStride)
                                ?? throw new InvalidOperationException("Mémoire insuffisante.");
            // L'écran d'accueil est enregistré sur fond noir ; un fond de format garde sa transparence.
            surface.Canvas.Clear(_screen ? SKColors.Black : SKColors.Transparent);
            ImageAdjuster.Draw(surface.Canvas, _source, _adjust, _previewWidth, _previewHeight, blurFill: true);
            surface.Canvas.Flush();
            _preview.AddDirtyRect(new Int32Rect(0, 0, _previewWidth, _previewHeight));
        }
        finally
        {
            _preview.Unlock();
        }
        PreviewImage.Source = _preview;
    }

    private void RenderCrop()
    {
        using var image = ImageAdjuster.RenderWhole(_source, _adjust, PreviewMaxWidth);
        var bitmap = new WriteableBitmap(image.Width, image.Height, 96, 96, PixelFormats.Pbgra32, null);
        bitmap.Lock();
        try
        {
            image.ReadPixels(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul), bitmap.BackBuffer, bitmap.BackBufferStride, 0, 0);
            bitmap.AddDirtyRect(new Int32Rect(0, 0, image.Width, image.Height));
        }
        finally
        {
            bitmap.Unlock();
        }
        CropImage.Source = bitmap;
        LayoutCrop();
    }

    /// <summary>Place l'image entière (au mieux dans la zone), le rectangle gardé, ses poignées et le voile autour.</summary>
    private void LayoutCrop()
    {
        if (CropImage.Source is not BitmapSource bitmap || CropHost.ActualWidth < 1 || CropHost.ActualHeight < 1) return;
        var scale = Math.Min(CropHost.ActualWidth / bitmap.PixelWidth, CropHost.ActualHeight / bitmap.PixelHeight);
        var width = bitmap.PixelWidth * scale;
        var height = bitmap.PixelHeight * scale;
        _imageRect = new Rect((CropHost.ActualWidth - width) / 2, (CropHost.ActualHeight - height) / 2, width, height);
        CropImage.Width = width;
        CropImage.Height = height;
        Canvas.SetLeft(CropImage, _imageRect.Left);
        Canvas.SetTop(CropImage, _imageRect.Top);

        var kept = new Rect(_imageRect.Left + _adjust.CropX * width, _imageRect.Top + _adjust.CropY * height,
            _adjust.CropWidth * width, _adjust.CropHeight * height);
        CropRect.Width = kept.Width;
        CropRect.Height = kept.Height;
        Canvas.SetLeft(CropRect, kept.Left);
        Canvas.SetTop(CropRect, kept.Top);
        Place(TopLeftThumb, kept.TopLeft);
        Place(TopRightThumb, kept.TopRight);
        Place(BottomLeftThumb, kept.BottomLeft);
        Place(BottomRightThumb, kept.BottomRight);
        CropMask.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children = { new RectangleGeometry(_imageRect), new RectangleGeometry(kept) },
        };
    }

    private static void Place(Thumb thumb, Point corner)
    {
        Canvas.SetLeft(thumb, corner.X - thumb.Width / 2);
        Canvas.SetTop(thumb, corner.Y - thumb.Height / 2);
    }

    private void Changed()
    {
        _adjust.Normalize();
        ShowControls();
        Redraw();
    }

    // ================================================================ Cadrage (fonds, accueil)

    private void FrameHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(PreviewImage);
        _dragFrom = _adjust.Clone();
        FrameHost.CaptureMouse();
        e.Handled = true;
    }

    private void FrameHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || _dragFrom == null || PreviewImage.ActualWidth < 1) return;
        var now = e.GetPosition(PreviewImage);
        _adjust.OffsetX = _dragFrom.OffsetX + (now.X - start.X) / PreviewImage.ActualWidth;
        _adjust.OffsetY = _dragFrom.OffsetY + (now.Y - start.Y) / PreviewImage.ActualHeight;
        _adjust.Normalize();
        Redraw();
    }

    private void FrameHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragFrom = null;
        FrameHost.ReleaseMouseCapture();
    }

    /// <summary>Zoom à la molette, autour du point visé.</summary>
    private void FrameHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (PreviewImage.ActualWidth < 1) return;
        var factor = Math.Pow(1.1, e.Delta / 120.0);
        var zoom = Math.Clamp(_adjust.Zoom * factor, ImageAdjustment.MinZoom, ImageAdjustment.MaxZoom);
        var point = e.GetPosition(PreviewImage);
        var x = point.X / PreviewImage.ActualWidth - 0.5;
        var y = point.Y / PreviewImage.ActualHeight - 0.5;
        var applied = zoom / _adjust.Zoom;
        _adjust.OffsetX = x + (_adjust.OffsetX - x) * applied;
        _adjust.OffsetY = y + (_adjust.OffsetY - y) * applied;
        _adjust.Zoom = zoom;
        Changed();
        e.Handled = true;
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        _adjust.Zoom = Math.Exp(e.NewValue);
        Changed();
    }

    private void Fill_Click(object sender, RoutedEventArgs e)
    {
        (_adjust.Zoom, _adjust.OffsetX, _adjust.OffsetY) = (1, 0, 0);
        Changed();
    }

    /// <summary>Toute l'image visible : le zoom qui la fait tenir dans le cadre, centrée.</summary>
    private void Whole_Click(object sender, RoutedEventArgs e)
    {
        var (width, height) = ImageAdjuster.OrientedSize(_source.Width, _source.Height, _adjust);
        var cover = Math.Max((double)_frameWidth / width, (double)_frameHeight / height);
        var contain = Math.Min((double)_frameWidth / width, (double)_frameHeight / height);
        (_adjust.Zoom, _adjust.OffsetX, _adjust.OffsetY) = (contain / cover, 0, 0);
        Changed();
    }

    private void GuideCheck_Changed(object sender, RoutedEventArgs e) =>
        GuideImage.Visibility = GuideCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    // ================================================================ Rognage (logo)

    private void CropHost_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutCrop();

    private void CropRect_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(CropHost);
        _dragFrom = _adjust.Clone();
        CropRect.CaptureMouse();
        e.Handled = true;
    }

    private void CropRect_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || _dragFrom == null || _imageRect.Width < 1) return;
        var now = e.GetPosition(CropHost);
        _adjust.CropX = Math.Clamp(_dragFrom.CropX + (now.X - start.X) / _imageRect.Width, 0, 1 - _adjust.CropWidth);
        _adjust.CropY = Math.Clamp(_dragFrom.CropY + (now.Y - start.Y) / _imageRect.Height, 0, 1 - _adjust.CropHeight);
        LayoutCrop();
    }

    private void CropRect_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragFrom = null;
        CropRect.ReleaseMouseCapture();
        ShowSharpness();
    }

    /// <summary>Poignée d'un coin : ses deux bords suivent la souris, sans sortir de l'image ni se croiser.</summary>
    private void CropThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb { Tag: string corner } || _imageRect.Width < 1) return;
        var dx = e.HorizontalChange / _imageRect.Width;
        var dy = e.VerticalChange / _imageRect.Height;
        var left = _adjust.CropX;
        var top = _adjust.CropY;
        var right = _adjust.CropX + _adjust.CropWidth;
        var bottom = _adjust.CropY + _adjust.CropHeight;
        const double min = ImageAdjustment.MinCrop;
        if (corner.Contains('L')) left = Math.Clamp(left + dx, 0, right - min);
        if (corner.Contains('R')) right = Math.Clamp(right + dx, left + min, 1);
        if (corner.Contains('T')) top = Math.Clamp(top + dy, 0, bottom - min);
        if (corner.Contains('B')) bottom = Math.Clamp(bottom + dy, top + min, 1);
        (_adjust.CropX, _adjust.CropY, _adjust.CropWidth, _adjust.CropHeight) = (left, top, right - left, bottom - top);
        LayoutCrop();
        ShowSharpness();
    }

    private void KeepAll_Click(object sender, RoutedEventArgs e)
    {
        (_adjust.CropX, _adjust.CropY, _adjust.CropWidth, _adjust.CropHeight) = (0, 0, 1, 1);
        LayoutCrop();
        ShowSharpness();
    }

    // ================================================================ Rotation, miroir, effet

    private void RotateLeft_Click(object sender, RoutedEventArgs e)
    {
        _adjust.RotateCounterClockwise();
        Changed();
    }

    private void RotateRight_Click(object sender, RoutedEventArgs e)
    {
        _adjust.RotateClockwise();
        Changed();
    }

    private void Mirror_Click(object sender, RoutedEventArgs e)
    {
        _adjust.ToggleMirror();
        Changed();
    }

    private void Effect_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _adjust.Effect = sender == EffectBw ? ImageEffect.BlackAndWhite : sender == EffectSepia ? ImageEffect.Sepia : ImageEffect.None;
        Changed();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _adjust = new ImageAdjustment();
        Changed();
    }

    // ================================================================ Valider, annuler

    private void Validate_Click(object sender, RoutedEventArgs e)
    {
        Result = _adjust.Clone().Normalize();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Fenêtre préparée sans l'afficher, aperçu déjà dessiné (captures de vérification).</summary>
    internal static ImageAdjustWindow ForCapture(string title, string sourcePath, ImageAdjustment adjustment, bool crop, int width, int height,
        LayoutDefinition? guide, bool screen)
    {
        var window = new ImageAdjustWindow(title, sourcePath, adjustment, crop, width, height, guide, screen);
        if (crop) window.RenderCrop();
        else window.RenderFrame();
        return window;
    }
}
