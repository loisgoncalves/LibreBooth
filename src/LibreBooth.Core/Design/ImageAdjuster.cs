using SkiaSharp;

namespace LibreBooth.Core.Design;

/// <summary>
/// Dessin d'une image importée selon ses réglages (<see cref="ImageAdjustment"/>). Le même code sert à l'aperçu de la
/// fenêtre « Ajuster l'image » (en petit) et au fichier enregistré (en grand) : ce qu'on voit est ce qui sera imprimé.
/// </summary>
public static class ImageAdjuster
{
    private static readonly SKSamplingOptions HighQuality = new(SKCubicResampler.Mitchell);

    private static readonly float[] GrayscaleMatrix =
    {
        0.2126f, 0.7152f, 0.0722f, 0, 0,
        0.2126f, 0.7152f, 0.0722f, 0, 0,
        0.2126f, 0.7152f, 0.0722f, 0, 0,
        0, 0, 0, 1, 0,
    };

    private static readonly float[] SepiaMatrix =
    {
        0.393f, 0.769f, 0.189f, 0, 0,
        0.349f, 0.686f, 0.168f, 0, 0,
        0.272f, 0.534f, 0.131f, 0, 0,
        0, 0, 0, 1, 0,
    };

    /// <summary>
    /// L'image dans un cadre de <paramref name="width"/> × <paramref name="height"/> : rotation, miroir, zoom, déplacement
    /// et effet. Avec <paramref name="blurFill"/>, la partie du cadre que l'image ne couvre pas reçoit la même image,
    /// agrandie et floutée ; sinon elle reste transparente.
    /// </summary>
    public static SKImage Render(SKBitmap source, ImageAdjustment adjustment, int width, int height, bool blurFill)
    {
        var info = new SKImageInfo(Math.Max(1, width), Math.Max(1, height), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info) ?? throw new InvalidOperationException("Mémoire insuffisante.");
        Draw(surface.Canvas, source, adjustment, info.Width, info.Height, blurFill);
        surface.Canvas.Flush();
        return surface.Snapshot();
    }

    /// <summary>Dessine l'image réglée dans le rectangle (0, 0, width, height) du canevas.</summary>
    public static void Draw(SKCanvas canvas, SKBitmap source, ImageAdjustment adjustment, int width, int height, bool blurFill)
    {
        var adjust = adjustment.Clone().Normalize();
        using var image = ImageOf(source);
        var (orientedWidth, orientedHeight) = OrientedSize(source.Width, source.Height, adjust);
        var frame = SKRect.Create(0, 0, width, height);
        var drawn = ImageRect(orientedWidth, orientedHeight, adjust, width, height);

        canvas.Save();
        canvas.ClipRect(frame);
        if (blurFill && !Covers(drawn, frame))
        {
            // Même image, couvrant tout le cadre, floutée : un peu plus grande pour que le flou ne s'éclaircisse pas aux bords.
            var cover = CoverRect(orientedWidth, orientedHeight, width, height, 1.08f);
            var sigma = Math.Max(width, height) / 45f;
            using var blur = EffectPaint(adjust.Effect);
            blur.ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
            DrawOriented(canvas, image, adjust, cover, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), blur);
        }
        using var paint = EffectPaint(adjust.Effect);
        DrawOriented(canvas, image, adjust, drawn, HighQuality, paint);
        canvas.Restore();
    }

    /// <summary>
    /// Le logo : image tournée et retournée, rognée (<see cref="ImageAdjustment.CropX"/>…), avec son effet, réduite à
    /// <paramref name="maxSide"/> pixels de côté au plus. La transparence est gardée.
    /// </summary>
    public static SKImage RenderCrop(SKBitmap source, ImageAdjustment adjustment, int maxSide)
    {
        var adjust = adjustment.Clone().Normalize();
        var (orientedWidth, orientedHeight) = OrientedSize(source.Width, source.Height, adjust);
        var crop = CropRect(orientedWidth, orientedHeight, adjust);
        var scale = Math.Min(1f, (float)maxSide / Math.Max(crop.Width, crop.Height));
        var width = Math.Max(1, (int)Math.Round(crop.Width * scale));
        var height = Math.Max(1, (int)Math.Round(crop.Height * scale));

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                            ?? throw new InvalidOperationException("Mémoire insuffisante.");
        surface.Canvas.Clear(SKColors.Transparent);
        using var image = ImageOf(source);
        using var paint = EffectPaint(adjust.Effect);
        // L'image tournée entière, placée pour que la partie rognée tombe dans le fichier.
        var whole = SKRect.Create(-crop.Left * width / crop.Width, -crop.Top * height / crop.Height,
            orientedWidth * width / crop.Width, orientedHeight * height / crop.Height);
        DrawOriented(surface.Canvas, image, adjust, whole, HighQuality, paint);
        surface.Canvas.Flush();
        return surface.Snapshot();
    }

    /// <summary>L'image entière, tournée, retournée et avec son effet, sans rognage (fond de l'outil de rognage du logo).</summary>
    public static SKImage RenderWhole(SKBitmap source, ImageAdjustment adjustment, int maxSide)
    {
        var whole = adjustment.Clone();
        (whole.CropX, whole.CropY, whole.CropWidth, whole.CropHeight) = (0, 0, 1, 1);
        return RenderCrop(source, whole, maxSide);
    }

    /// <summary>Taille de l'image une fois tournée (quart de tour : largeur et hauteur échangées).</summary>
    public static (int Width, int Height) OrientedSize(int width, int height, ImageAdjustment adjustment) =>
        adjustment.SwapsAxes ? (height, width) : (width, height);

    /// <summary>
    /// Rapport entre les pixels de l'image d'origine et ceux du fichier final (en dessous de 1 : l'image est agrandie et
    /// perd en netteté). Pour le cadre <paramref name="width"/> × <paramref name="height"/>.
    /// </summary>
    public static double Sharpness(int sourceWidth, int sourceHeight, ImageAdjustment adjustment, int width, int height)
    {
        var (w, h) = OrientedSize(sourceWidth, sourceHeight, adjustment);
        if (w <= 0 || h <= 0) return 0;
        var drawn = ImageRect(w, h, adjustment.Clone().Normalize(), width, height);
        return w / (double)drawn.Width;
    }

    /// <summary>Rectangle où l'image est dessinée dans le cadre : couvrir × zoom, centre déplacé.</summary>
    public static SKRect ImageRect(int imageWidth, int imageHeight, ImageAdjustment adjustment, int width, int height)
    {
        var scale = Math.Max((float)width / imageWidth, (float)height / imageHeight) * (float)adjustment.Zoom;
        var drawnWidth = imageWidth * scale;
        var drawnHeight = imageHeight * scale;
        var centerX = width / 2f + (float)adjustment.OffsetX * width;
        var centerY = height / 2f + (float)adjustment.OffsetY * height;
        return SKRect.Create(centerX - drawnWidth / 2f, centerY - drawnHeight / 2f, drawnWidth, drawnHeight);
    }

    private static SKRect CoverRect(int imageWidth, int imageHeight, int width, int height, float extra)
    {
        var scale = Math.Max((float)width / imageWidth, (float)height / imageHeight) * extra;
        var w = imageWidth * scale;
        var h = imageHeight * scale;
        return SKRect.Create((width - w) / 2f, (height - h) / 2f, w, h);
    }

    private static SKRect CropRect(int width, int height, ImageAdjustment adjustment) => SKRect.Create(
        (float)(adjustment.CropX * width), (float)(adjustment.CropY * height),
        Math.Max(1f, (float)(adjustment.CropWidth * width)), Math.Max(1f, (float)(adjustment.CropHeight * height)));

    /// <summary>Le cadre est entièrement couvert (à un demi-pixel près).</summary>
    private static bool Covers(SKRect drawn, SKRect frame) =>
        drawn.Left <= frame.Left + 0.5f && drawn.Top <= frame.Top + 0.5f && drawn.Right >= frame.Right - 0.5f && drawn.Bottom >= frame.Bottom - 0.5f;

    /// <summary>
    /// Dessine l'image d'origine pour que, tournée puis retournée, elle remplisse <paramref name="dest"/> (rectangle de
    /// l'image tournée), sans copie intermédiaire : l'image d'origine peut faire 4000 px.
    /// </summary>
    private static void DrawOriented(SKCanvas canvas, SKImage image, ImageAdjustment adjustment, SKRect dest, SKSamplingOptions sampling, SKPaint paint)
    {
        var (orientedWidth, _) = OrientedSize(image.Width, image.Height, adjustment);
        var scale = dest.Width / orientedWidth;
        canvas.Save();
        canvas.Translate(dest.MidX, dest.MidY);
        if (adjustment.Mirror) canvas.Scale(-1, 1);
        canvas.RotateDegrees(adjustment.Rotation);
        var width = image.Width * scale;
        var height = image.Height * scale;
        canvas.DrawImage(image, SKRect.Create(-width / 2f, -height / 2f, width, height), sampling, paint);
        canvas.Restore();
    }

    /// <summary>L'image à dessiner, sans recopier ses pixels quand c'est possible.</summary>
    private static SKImage ImageOf(SKBitmap source)
    {
        source.SetImmutable();
        return SKImage.FromBitmap(source);
    }

    private static SKPaint EffectPaint(ImageEffect effect) => new()
    {
        IsAntialias = true,
        ColorFilter = effect switch
        {
            ImageEffect.BlackAndWhite => SKColorFilter.CreateColorMatrix(GrayscaleMatrix),
            ImageEffect.Sepia => SKColorFilter.CreateColorMatrix(SepiaMatrix),
            _ => null,
        },
    };
}
