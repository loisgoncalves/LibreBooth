using LibreBooth.Core.Design;
using LibreBooth.Core.Layouts;
using SkiaSharp;

namespace LibreBooth.Core.Tests;

/// <summary>Version 3.4.0 : rendu d'une image importée selon ses réglages (cadrage, rotation, miroir, effet, rognage).</summary>
public sealed class ImageAdjusterTests
{
    /// <summary>Moitié gauche rouge, moitié droite bleue, 400 × 200.</summary>
    private static SKBitmap Split()
    {
        var bitmap = new SKBitmap(new SKImageInfo(400, 200, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        using var red = new SKPaint { Color = SKColors.Red };
        using var blue = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(0, 0, 200, 200, red);
        canvas.DrawRect(200, 0, 200, 200, blue);
        return bitmap;
    }

    private static SKBitmap Solid(SKColor color, int width = 400, int height = 200)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(color);
        return bitmap;
    }

    private static SKBitmap Pixels(SKImage image) => SKBitmap.FromImage(image);

    [Fact]
    public void Default_settings_crop_at_the_centre_like_before()
    {
        using var source = Split();
        using var image = ImageAdjuster.Render(source, new ImageAdjustment(), 300, 300, blurFill: true);
        using var pixels = Pixels(image);

        // Image 2:1 dans un cadre carré : on garde le centre, moitié rouge, moitié bleue.
        Images.AssertColorNear(SKColors.Red, pixels.GetPixel(20, 150), 10);
        Images.AssertColorNear(SKColors.Blue, pixels.GetPixel(280, 150), 10);
        Assert.Equal(255, pixels.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public void Zoom_and_offset_move_the_image_in_the_frame()
    {
        using var source = Split();
        // Zoom 2 et image poussée vers la droite : le cadre ne montre plus que le rouge.
        var adjust = new ImageAdjustment { Zoom = 2, OffsetX = 0.5 };
        using var image = ImageAdjuster.Render(source, adjust, 300, 300, blurFill: true);
        using var pixels = Pixels(image);

        Images.AssertColorNear(SKColors.Red, pixels.GetPixel(20, 150), 10);
        Images.AssertColorNear(SKColors.Red, pixels.GetPixel(280, 150), 10);
    }

    [Fact]
    public void Zooming_out_fills_the_empty_part_with_the_blurred_image()
    {
        using var source = Solid(SKColors.Green);
        var adjust = new ImageAdjustment { Zoom = 0.4 };

        using (var blurred = ImageAdjuster.Render(source, adjust, 300, 300, blurFill: true))
        using (var pixels = Pixels(blurred))
        {
            foreach (var (x, y) in new[] { (0, 0), (299, 0), (0, 299), (299, 299), (150, 5) })
            {
                Assert.Equal(255, pixels.GetPixel(x, y).Alpha);
                Images.AssertColorNear(SKColors.Green, pixels.GetPixel(x, y), 20);
            }
        }

        using (var plain = ImageAdjuster.Render(source, adjust, 300, 300, blurFill: false))
        using (var pixels = Pixels(plain))
        {
            Assert.Equal(0, pixels.GetPixel(0, 0).Alpha);
            Images.AssertColorNear(SKColors.Green, pixels.GetPixel(150, 150), 10);
        }
    }

    [Fact]
    public void Quarter_turn_puts_the_left_side_on_top()
    {
        using var source = Split();
        var adjust = new ImageAdjustment();
        adjust.RotateClockwise();
        Assert.Equal(90, adjust.Rotation);

        using var image = ImageAdjuster.Render(source, adjust, 200, 400, blurFill: false);
        using var pixels = Pixels(image);
        Images.AssertColorNear(SKColors.Red, pixels.GetPixel(100, 30), 10);
        Images.AssertColorNear(SKColors.Blue, pixels.GetPixel(100, 370), 10);
    }

    [Fact]
    public void Mirror_swaps_left_and_right()
    {
        using var source = Split();
        var adjust = new ImageAdjustment();
        adjust.ToggleMirror();

        using var image = ImageAdjuster.Render(source, adjust, 400, 200, blurFill: false);
        using var pixels = Pixels(image);
        Images.AssertColorNear(SKColors.Blue, pixels.GetPixel(30, 100), 10);
        Images.AssertColorNear(SKColors.Red, pixels.GetPixel(370, 100), 10);
    }

    [Fact]
    public void Turning_right_a_mirrored_image_turns_what_is_seen()
    {
        using var source = Split();
        var adjust = new ImageAdjustment();
        adjust.ToggleMirror();
        adjust.RotateClockwise();

        // Vue miroir : bleu à gauche. Un quart de tour à droite met la gauche en haut : bleu en haut.
        using var image = ImageAdjuster.Render(source, adjust, 200, 400, blurFill: false);
        using var pixels = Pixels(image);
        Images.AssertColorNear(SKColors.Blue, pixels.GetPixel(100, 30), 10);
        Images.AssertColorNear(SKColors.Red, pixels.GetPixel(100, 370), 10);
    }

    [Fact]
    public void Effects_change_the_colours()
    {
        using var source = Solid(new SKColor(200, 60, 40));

        using (var image = ImageAdjuster.Render(source, new ImageAdjustment { Effect = ImageEffect.BlackAndWhite }, 100, 50, false))
        using (var pixels = Pixels(image))
        {
            var c = pixels.GetPixel(50, 25);
            Assert.InRange(Math.Abs(c.Red - c.Green), 0, 2);
            Assert.InRange(Math.Abs(c.Green - c.Blue), 0, 2);
        }

        using (var image = ImageAdjuster.Render(source, new ImageAdjustment { Effect = ImageEffect.Sepia }, 100, 50, false))
        using (var pixels = Pixels(image))
        {
            var c = pixels.GetPixel(50, 25);
            Assert.True(c.Red > c.Green && c.Green > c.Blue, $"Sépia attendu, obtenu {c}");
        }
    }

    [Fact]
    public void Logo_crop_keeps_only_the_chosen_part()
    {
        using var source = Split();
        var adjust = new ImageAdjustment { CropX = 0.5, CropWidth = 0.5 };

        using var image = ImageAdjuster.RenderCrop(source, adjust, 1200);
        using var pixels = Pixels(image);
        Assert.Equal((200, 200), (pixels.Width, pixels.Height));
        Images.AssertColorNear(SKColors.Blue, pixels.GetPixel(5, 100), 10);
        Images.AssertColorNear(SKColors.Blue, pixels.GetPixel(195, 100), 10);
    }

    [Fact]
    public void Crop_follows_rotation_and_mirror()
    {
        var adjust = new ImageAdjustment { CropX = 0, CropY = 0, CropWidth = 0.5, CropHeight = 1 };
        adjust.RotateClockwise();
        Assert.Equal((0.0, 0.0, 1.0, 0.5), (adjust.CropX, adjust.CropY, adjust.CropWidth, adjust.CropHeight));
        adjust.RotateCounterClockwise();
        Assert.Equal((0.0, 0.0, 0.5, 1.0), (adjust.CropX, adjust.CropY, adjust.CropWidth, adjust.CropHeight));
        adjust.ToggleMirror();
        Assert.Equal(0.5, adjust.CropX, 6);
    }

    [Fact]
    public void Normalize_keeps_values_in_range()
    {
        var adjust = new ImageAdjustment
        {
            Zoom = 50, OffsetX = -9, OffsetY = double.NaN, Rotation = 450, Effect = (ImageEffect)42,
            CropX = 0.9, CropWidth = 0.5, CropY = -1, CropHeight = 0,
        }.Normalize();

        Assert.Equal(ImageAdjustment.MaxZoom, adjust.Zoom);
        Assert.Equal(-ImageAdjustment.MaxOffset, adjust.OffsetX);
        Assert.Equal(0, adjust.OffsetY);
        Assert.Equal(90, adjust.Rotation);
        Assert.Equal(ImageEffect.None, adjust.Effect);
        Assert.Equal(0.5, adjust.CropX, 6);
        Assert.Equal(0, adjust.CropY);
        Assert.Equal(ImageAdjustment.MinCrop, adjust.CropHeight);
        Assert.Equal(270, new ImageAdjustment { Rotation = -90 }.Normalize().Rotation);
    }

    [Fact]
    public void Sharpness_drops_when_a_small_image_is_zoomed()
    {
        Assert.Equal(1, ImageAdjuster.Sharpness(1800, 1200, new ImageAdjustment(), 1800, 1200), 3);
        Assert.Equal(0.5, ImageAdjuster.Sharpness(1800, 1200, new ImageAdjustment { Zoom = 2 }, 1800, 1200), 3);
    }

    [Fact]
    public void Guide_overlay_is_transparent_outside_the_zones()
    {
        using var image = DesignGuide.Render(TemplateSeeder.CreatePostcard(), overlay: true);
        using var pixels = Pixels(image);
        Assert.Equal(0, pixels.GetPixel(2, pixels.Height / 2).Alpha);
    }
}

/// <summary>Version 3.4.0 : l'original des images importées est gardé, avec leurs réglages, pour les reprendre.</summary>
public sealed class AdjustableImagesTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder(string eventFolder) => CustomizationStore.FolderFor(eventFolder);

    private string SplitJpeg(string name) =>
        Images.WriteSplitJpeg(Path.Combine(_temp.Root, name), 1800, 1200, SKColors.Red, SKColors.Blue);

    [Fact]
    public void Imported_background_keeps_its_original_and_settings()
    {
        var eventFolder = _temp.Sub("evenement");
        var customization = CustomizationStore.Load(eventFolder);
        var adjust = new ImageAdjustment { Zoom = 1.5, Effect = ImageEffect.Sepia };

        CustomizationStore.ImportBackground(eventFolder, customization, DesignStyles.Postcard, SplitJpeg("fond.jpg"), 1800, 1200, adjust);

        var reloaded = CustomizationStore.Load(eventFolder);
        var key = CustomizationStore.BackgroundKey(DesignStyles.Postcard);
        var entry = reloaded.Images[key];
        Assert.True(File.Exists(Path.Combine(Folder(eventFolder), entry.OriginalFile)));
        Assert.Equal(1.5, entry.Adjustment.Zoom);
        Assert.Equal(ImageEffect.Sepia, CustomizationStore.AdjustmentFor(eventFolder, reloaded, key).Effect);
    }

    [Fact]
    public void Readjusting_redraws_the_background_from_the_original()
    {
        var eventFolder = _temp.Sub("evenement");
        var customization = CustomizationStore.Load(eventFolder);
        CustomizationStore.ImportBackground(eventFolder, customization, DesignStyles.Postcard, SplitJpeg("fond.jpg"), 1800, 1200);
        var file = Path.Combine(Folder(eventFolder), customization.Design.Backgrounds[DesignStyles.Postcard]);
        using (var before = SKBitmap.Decode(file)) Images.AssertColorNear(SKColors.Red, before.GetPixel(100, 600));

        CustomizationStore.ReadjustBackground(eventFolder, customization, DesignStyles.Postcard, 1800, 1200, new ImageAdjustment { Mirror = true });

        using var after = SKBitmap.Decode(file);
        Images.AssertColorNear(SKColors.Blue, after.GetPixel(100, 600));
        Images.AssertColorNear(SKColors.Red, after.GetPixel(1700, 600));
        Assert.True(CustomizationStore.Load(eventFolder).Images[CustomizationStore.BackgroundKey(DesignStyles.Postcard)].Adjustment.Mirror);
    }

    [Fact]
    public void Background_imported_before_340_can_still_be_adjusted()
    {
        var eventFolder = _temp.Sub("evenement");
        var customization = CustomizationStore.Load(eventFolder);
        CustomizationStore.ImportBackground(eventFolder, customization, DesignStyles.Postcard, SplitJpeg("fond.jpg"), 1800, 1200);
        // Comme une personnalisation d'avant la 3.4.0 : pas d'original gardé.
        var key = CustomizationStore.BackgroundKey(DesignStyles.Postcard);
        File.Delete(Path.Combine(Folder(eventFolder), customization.Images[key].OriginalFile));
        customization.Images.Clear();
        CustomizationStore.Save(eventFolder, customization);

        var current = Path.Combine(Folder(eventFolder), customization.Design.Backgrounds[DesignStyles.Postcard]);
        Assert.Equal(current, CustomizationStore.AdjustableSource(eventFolder, customization, key, current));
        Assert.Equal(1, CustomizationStore.AdjustmentFor(eventFolder, customization, key).Zoom);

        CustomizationStore.ReadjustBackground(eventFolder, customization, DesignStyles.Postcard, 1800, 1200, new ImageAdjustment { Mirror = true });

        Assert.True(File.Exists(Path.Combine(Folder(eventFolder), customization.Images[key].OriginalFile)));
        using var after = SKBitmap.Decode(current);
        Images.AssertColorNear(SKColors.Blue, after.GetPixel(100, 600));
    }

    [Fact]
    public void Removing_an_image_deletes_its_original()
    {
        var eventFolder = _temp.Sub("evenement");
        var customization = CustomizationStore.Load(eventFolder);
        CustomizationStore.ImportBackground(eventFolder, customization, DesignStyles.Postcard, SplitJpeg("fond.jpg"), 1800, 1200);
        CustomizationStore.ImportLogo(eventFolder, customization, SplitJpeg("logo.jpg"));
        CustomizationStore.ImportAttractBackground(eventFolder, customization, SplitJpeg("accueil.jpg"));
        Assert.Equal(3, Directory.GetFiles(Folder(eventFolder), "original-*").Length);

        CustomizationStore.RemoveBackground(eventFolder, customization, DesignStyles.Postcard);
        CustomizationStore.RemoveLogo(eventFolder, customization);
        CustomizationStore.RemoveAttractBackground(eventFolder, customization);

        Assert.Empty(Directory.GetFiles(Folder(eventFolder), "original-*"));
        Assert.Empty(CustomizationStore.Load(eventFolder).Images);
    }

    [Fact]
    public void Copying_a_customization_copies_originals_and_settings()
    {
        var source = _temp.Sub("source");
        var target = _temp.Sub("cible");
        var customization = CustomizationStore.Load(source);
        CustomizationStore.ImportLogo(source, customization, SplitJpeg("logo.jpg"), new ImageAdjustment { CropWidth = 0.5 });

        var copy = CustomizationStore.CopyFrom(source, target);

        var entry = copy.Images[CustomizationStore.LogoKey];
        Assert.True(File.Exists(Path.Combine(Folder(target), entry.OriginalFile)));
        Assert.Equal(0.5, entry.Adjustment.CropWidth);
    }

    [Fact]
    public void Logo_is_cropped_and_attract_image_is_redrawn_under_a_new_name()
    {
        var eventFolder = _temp.Sub("evenement");
        var customization = CustomizationStore.Load(eventFolder);

        CustomizationStore.ImportLogo(eventFolder, customization, SplitJpeg("logo.jpg"), new ImageAdjustment { CropX = 0.5, CropWidth = 0.5 });
        using (var logo = SKBitmap.Decode(Path.Combine(Folder(eventFolder), CustomizationStore.LogoFileName)))
        {
            Assert.Equal((900, 1200), (logo.Width, logo.Height));
            Images.AssertColorNear(SKColors.Blue, logo.GetPixel(450, 600));
        }

        var first = CustomizationStore.ImportAttractBackground(eventFolder, customization, SplitJpeg("accueil.jpg"));
        Thread.Sleep(5);
        CustomizationStore.ReadjustAttract(eventFolder, customization, new ImageAdjustment { Zoom = 0.5 });
        Assert.NotEqual(first.FileName, customization.AttractBackground);
        Assert.False(File.Exists(Path.Combine(Folder(eventFolder), first.FileName)));
        using var screen = SKBitmap.Decode(CustomizationStore.AttractBackgroundPath(eventFolder, customization)!);
        Assert.Equal((1920, 1080), (screen.Width, screen.Height));
        // Dézoomée : les côtés reçoivent l'image floutée, pas du noir.
        var corner = screen.GetPixel(5, 5);
        Assert.True(corner.Red > 120 || corner.Blue > 120, $"Flou attendu dans le coin, obtenu {corner}");
    }

    [Fact]
    public void Original_file_name_never_leaves_the_folder()
    {
        var customization = new EventCustomization();
        customization.Images["logo"] = new AdjustedImage { OriginalFile = @"..\..\autre\photo.jpg" };
        customization.Normalize();
        Assert.Equal("photo.jpg", customization.Images["logo"].OriginalFile);
    }
}
