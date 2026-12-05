using LibreBooth.Core.Events;
using LibreBooth.Core.Layouts;
using LibreBooth.Core.Util;
using Serilog;
using SkiaSharp;

namespace LibreBooth.Core.Design;

/// <summary>Résultat de l'import d'un fond : les proportions de l'image d'origine ont-elles obligé à la recadrer ?</summary>
public sealed record BackgroundImport(string FileName, int SourceWidth, int SourceHeight, bool Cropped);

/// <summary>
/// Personnalisation d'un événement, rangée dans son dossier caché :
/// Evenements\&lt;événement&gt;\.librebooth\personnalisation\ (personnalisation.json, fonds, logo, aperçus).
/// </summary>
public static class CustomizationStore
{
    public const string FolderName = "personnalisation";
    public const string FileName = "personnalisation.json";
    public const string LogoFileName = "logo.png";
    /// <summary>Taille des écrans du photobooth : l'image d'accueil y est mise exactement (recadrée au centre).</summary>
    public const int ScreenWidth = 1920;
    public const int ScreenHeight = 1080;
    private const string AttractFilePrefix = "accueil-";
    private const string PreviewsFolderName = "apercus";
    private const int MaxLogoSide = 1200;
    /// <summary>Clés des images ajustables (personnalisation.json, « Images ») ; un fond : <see cref="BackgroundKey"/>.</summary>
    public const string LogoKey = "logo";
    public const string AttractKey = "accueil";
    /// <summary>Les originaux gardés pour l'ajustement sont réduits à 4000 px de côté au plus.</summary>
    public const int MaxOriginalSide = 4000;
    private const string OriginalPrefix = "original-";

    private static readonly ILogger Logger = Log.ForContext(typeof(CustomizationStore));

    public static string FolderFor(string eventFolder) => Path.Combine(BoothEvent.DataFolderFor(eventFolder), FolderName);

    public static string PreviewsFolderFor(string eventFolder) => Path.Combine(FolderFor(eventFolder), PreviewsFolderName);

    /// <summary>Lit la personnalisation ; sans fichier (événement neuf ou ancien), renvoie les réglages par défaut.</summary>
    public static EventCustomization Load(string eventFolder)
    {
        var file = Path.Combine(FolderFor(eventFolder), FileName);
        try
        {
            if (File.Exists(file))
            {
                var loaded = JsonDefaults.Read<EventCustomization>(file);
                if (loaded != null) return loaded.Normalize();
            }
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Personnalisation illisible, réglages par défaut utilisés : {File}", file);
        }
        return new EventCustomization { Templates = TemplateSeeder.DefaultTemplateIds.ToList(), IsNew = true }.Normalize();
    }

    public static void Save(string eventFolder, EventCustomization customization)
    {
        customization.Normalize();
        JsonDefaults.Write(Path.Combine(FolderFor(eventFolder), FileName), customization);
        customization.IsNew = false;
    }

    /// <summary>Clé de l'image ajustable d'un fond, pour ce style de modèle.</summary>
    public static string BackgroundKey(string style) => "fond-" + TextUtil.Slug(style);

    /// <summary>
    /// Copie le fond choisi par l'opérateur, mis exactement à la taille du modèle selon ses réglages (par défaut : recadré
    /// au centre si ses proportions diffèrent). La transparence d'un PNG est conservée, l'original est gardé.
    /// </summary>
    public static BackgroundImport ImportBackground(string eventFolder, EventCustomization customization, string style, string sourcePath, int width, int height,
        ImageAdjustment? adjustment = null)
    {
        var (sourceWidth, sourceHeight) = ReadSize(sourcePath);
        if (sourceWidth <= 0 || sourceHeight <= 0) throw new InvalidDataException("Cette image n'est pas lisible (PNG ou JPG attendu).");
        var adjust = (adjustment ?? new ImageAdjustment()).Clone().Normalize();
        var cropped = Math.Abs((double)sourceWidth / sourceHeight - (double)width / height) > 0.02;

        KeepOriginal(eventFolder, customization, BackgroundKey(style), sourcePath, adjust);
        var fileName = WriteBackground(eventFolder, customization, style, width, height);
        // Importer un fond, c'est vouloir l'utiliser : mode « Mes propres images ».
        customization.Design.OwnImages = true;
        Save(eventFolder, customization);
        Logger.Information("Fond personnalisé importé pour {Style} : {Source} ({Width}×{Height}{Cropped})",
            style, Path.GetFileName(sourcePath), sourceWidth, sourceHeight, cropped ? ", recadré" : "");
        return new BackgroundImport(fileName, sourceWidth, sourceHeight, cropped);
    }

    /// <summary>Refait le fond de ce style avec de nouveaux réglages, depuis l'image d'origine gardée.</summary>
    public static void ReadjustBackground(string eventFolder, EventCustomization customization, string style, int width, int height, ImageAdjustment adjustment)
    {
        var current = customization.Design.StoredBackgroundFor(style) ?? throw new InvalidOperationException("Aucun fond à ajuster pour ce format.");
        Readjust(eventFolder, customization, BackgroundKey(style), Path.Combine(FolderFor(eventFolder), current), adjustment);
        WriteBackground(eventFolder, customization, style, width, height);
        Save(eventFolder, customization);
        Logger.Information("Fond de {Style} ajusté", style);
    }

    private static string WriteBackground(string eventFolder, EventCustomization customization, string style, int width, int height)
    {
        var entry = customization.Images[BackgroundKey(style)];
        using var image = RenderFromOriginal(eventFolder, entry, width, height, blurFill: true);
        var fileName = $"fond-{TextUtil.Slug(style)}.png";
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        {
            AtomicFile.WriteAllBytes(Path.Combine(FolderFor(eventFolder), fileName), data.ToArray());
        }
        customization.Design.Backgrounds[style] = fileName;
        return fileName;
    }

    public static void RemoveBackground(string eventFolder, EventCustomization customization, string style)
    {
        if (customization.Design.Backgrounds.Remove(style, out var file))
        {
            AtomicFile.TryDelete(Path.Combine(FolderFor(eventFolder), file));
        }
        ForgetOriginal(eventFolder, customization, BackgroundKey(style));
        Save(eventFolder, customization);
    }

    /// <summary>Copie le logo selon ses réglages (rognage, rotation, effet), réduit à 1200 px au plus, transparence conservée.</summary>
    public static void ImportLogo(string eventFolder, EventCustomization customization, string sourcePath, ImageAdjustment? adjustment = null)
    {
        var (sourceWidth, sourceHeight) = ReadSize(sourcePath);
        if (sourceWidth <= 0 || sourceHeight <= 0) throw new InvalidDataException("Ce logo n'est pas lisible (PNG ou JPG attendu).");
        KeepOriginal(eventFolder, customization, LogoKey, sourcePath, (adjustment ?? new ImageAdjustment()).Clone().Normalize());
        WriteLogo(eventFolder, customization);
        Save(eventFolder, customization);
        Logger.Information("Logo importé : {Source} ({Width}×{Height})", Path.GetFileName(sourcePath), sourceWidth, sourceHeight);
    }

    /// <summary>Refait le logo avec de nouveaux réglages, depuis l'image d'origine gardée.</summary>
    public static void ReadjustLogo(string eventFolder, EventCustomization customization, ImageAdjustment adjustment)
    {
        var current = customization.Design.LogoFile ?? throw new InvalidOperationException("Aucun logo à ajuster.");
        Readjust(eventFolder, customization, LogoKey, Path.Combine(FolderFor(eventFolder), current), adjustment);
        WriteLogo(eventFolder, customization);
        Save(eventFolder, customization);
        Logger.Information("Logo ajusté");
    }

    private static void WriteLogo(string eventFolder, EventCustomization customization)
    {
        var entry = customization.Images[LogoKey];
        using var source = LoadOriginal(eventFolder, entry, MaxOriginalSide);
        using var image = ImageAdjuster.RenderCrop(source, entry.Adjustment, MaxLogoSide);
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        {
            AtomicFile.WriteAllBytes(Path.Combine(FolderFor(eventFolder), LogoFileName), data.ToArray());
        }
        customization.Design.LogoFile = LogoFileName;
    }

    public static void RemoveLogo(string eventFolder, EventCustomization customization)
    {
        if (!string.IsNullOrEmpty(customization.Design.LogoFile))
        {
            AtomicFile.TryDelete(Path.Combine(FolderFor(eventFolder), customization.Design.LogoFile));
        }
        customization.Design.LogoFile = null;
        ForgetOriginal(eventFolder, customization, LogoKey);
        Save(eventFolder, customization);
    }

    /// <summary>
    /// Copie l'image de l'écran d'accueil, mise à la taille de l'écran (1920 × 1080) selon ses réglages (par défaut :
    /// recadrée au centre si ses proportions diffèrent). Chaque import a son propre nom de fichier : l'écran affiche bien
    /// la nouvelle image.
    /// </summary>
    public static BackgroundImport ImportAttractBackground(string eventFolder, EventCustomization customization, string sourcePath, ImageAdjustment? adjustment = null)
    {
        var (sourceWidth, sourceHeight) = ReadSize(sourcePath);
        if (sourceWidth <= 0 || sourceHeight <= 0) throw new InvalidDataException("Cette image n'est pas lisible (PNG ou JPG attendu).");
        var cropped = Math.Abs((double)sourceWidth / sourceHeight - (double)ScreenWidth / ScreenHeight) > 0.02;
        KeepOriginal(eventFolder, customization, AttractKey, sourcePath, (adjustment ?? new ImageAdjustment()).Clone().Normalize());
        var fileName = WriteAttract(eventFolder, customization);
        Save(eventFolder, customization);
        Logger.Information("Image d'accueil importée : {Source} ({Width}×{Height}{Cropped})",
            Path.GetFileName(sourcePath), sourceWidth, sourceHeight, cropped ? ", recadrée" : "");
        return new BackgroundImport(fileName, sourceWidth, sourceHeight, cropped);
    }

    /// <summary>Refait l'image d'accueil avec de nouveaux réglages, depuis l'image d'origine gardée.</summary>
    public static void ReadjustAttract(string eventFolder, EventCustomization customization, ImageAdjustment adjustment)
    {
        var current = AttractBackgroundPath(eventFolder, customization) ?? throw new InvalidOperationException("Aucune image d'accueil à ajuster.");
        Readjust(eventFolder, customization, AttractKey, current, adjustment);
        WriteAttract(eventFolder, customization);
        Save(eventFolder, customization);
        Logger.Information("Image d'accueil ajustée");
    }

    private static string WriteAttract(string eventFolder, EventCustomization customization)
    {
        var entry = customization.Images[AttractKey];
        using var image = RenderFromOriginal(eventFolder, entry, ScreenWidth, ScreenHeight, blurFill: true, SKColors.Black);
        var folder = FolderFor(eventFolder);
        var fileName = $"{AttractFilePrefix}{DateTime.Now:yyyyMMdd-HHmmss-fff}.jpg";
        using (var data = image.Encode(SKEncodedImageFormat.Jpeg, 90))
        {
            AtomicFile.WriteAllBytes(Path.Combine(folder, fileName), data.ToArray());
        }
        DeleteOtherAttractFiles(folder, fileName);
        customization.AttractBackground = fileName;
        return fileName;
    }

    public static void RemoveAttractBackground(string eventFolder, EventCustomization customization)
    {
        customization.AttractBackground = null;
        DeleteOtherAttractFiles(FolderFor(eventFolder), keep: null);
        ForgetOriginal(eventFolder, customization, AttractKey);
        Save(eventFolder, customization);
    }

    /// <summary>Chemin de l'image d'accueil de l'événement, ou null s'il n'en a pas (ou si le fichier a disparu).</summary>
    public static string? AttractBackgroundPath(string eventFolder, EventCustomization customization)
    {
        if (string.IsNullOrWhiteSpace(customization.AttractBackground)) return null;
        var path = Path.Combine(FolderFor(eventFolder), customization.AttractBackground);
        return File.Exists(path) ? path : null;
    }

    private static void DeleteOtherAttractFiles(string folder, string? keep)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var old in Directory.GetFiles(folder, AttractFilePrefix + "*"))
        {
            if (!string.Equals(Path.GetFileName(old), keep, StringComparison.OrdinalIgnoreCase)) AtomicFile.TryDelete(old);
        }
    }

    // ================================================================ Images ajustables (originaux et réglages)

    /// <summary>
    /// Image à montrer dans l'outil « Ajuster l'image » : l'original gardé, ou à défaut (image importée avant la 3.4.0)
    /// l'image actuelle, déjà mise au format. Null s'il n'y a pas d'image.
    /// </summary>
    public static string? AdjustableSource(string eventFolder, EventCustomization customization, string key, string? currentFile)
    {
        if (customization.Images.TryGetValue(key, out var entry))
        {
            var original = Path.Combine(FolderFor(eventFolder), entry.OriginalFile);
            if (File.Exists(original)) return original;
        }
        return currentFile != null && File.Exists(currentFile) ? currentFile : null;
    }

    /// <summary>
    /// Réglages actuels de cette image. Sans original gardé (image d'avant la 3.4.0), ceux par défaut : l'image actuelle,
    /// déjà au format, est alors le point de départ.
    /// </summary>
    public static ImageAdjustment AdjustmentFor(string eventFolder, EventCustomization customization, string key) =>
        customization.Images.TryGetValue(key, out var entry) && File.Exists(Path.Combine(FolderFor(eventFolder), entry.OriginalFile))
            ? entry.Adjustment.Clone().Normalize()
            : new ImageAdjustment();

    /// <summary>
    /// Copie de l'image d'origine (orientation EXIF appliquée, 4000 px de côté au plus) : PNG si elle a de la
    /// transparence, sinon JPG. Elle remplace l'original précédent de cette image.
    /// </summary>
    private static void KeepOriginal(string eventFolder, EventCustomization customization, string key, string sourcePath, ImageAdjustment adjustment)
    {
        var folder = FolderFor(eventFolder);
        Directory.CreateDirectory(folder);
        bool transparent;
        using (var codec = SKCodec.Create(sourcePath)) transparent = codec != null && codec.Info.AlphaType != SKAlphaType.Opaque;
        using var bitmap = LayoutCompositor.LoadOriented(sourcePath, MaxOriginalSide, MaxOriginalSide, 0)
                           ?? throw new InvalidDataException("Cette image n'est pas lisible (PNG ou JPG attendu).");
        var scale = Math.Min(1f, (float)MaxOriginalSide / Math.Max(bitmap.Width, bitmap.Height));
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                            ?? throw new InvalidOperationException("Mémoire insuffisante.");
        surface.Canvas.Clear(SKColors.Transparent);
        using (var image = SKImage.FromBitmap(bitmap))
        {
            surface.Canvas.DrawImage(image, SKRect.Create(0, 0, width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
        }
        surface.Canvas.Flush();

        var fileName = OriginalPrefix + key + (transparent ? ".png" : ".jpg");
        using (var snapshot = surface.Snapshot())
        using (var data = transparent ? snapshot.Encode(SKEncodedImageFormat.Png, 100) : snapshot.Encode(SKEncodedImageFormat.Jpeg, 95))
        {
            AtomicFile.WriteAllBytes(Path.Combine(folder, fileName), data.ToArray());
        }
        foreach (var other in Directory.GetFiles(folder, OriginalPrefix + key + ".*"))
        {
            if (!string.Equals(Path.GetFileName(other), fileName, StringComparison.OrdinalIgnoreCase)) AtomicFile.TryDelete(other);
        }
        customization.Images[key] = new AdjustedImage { OriginalFile = fileName, Adjustment = adjustment };
    }

    /// <summary>
    /// Nouveaux réglages d'une image déjà importée. Une image d'avant la 3.4.0 n'a pas d'original : l'image actuelle
    /// (<paramref name="currentPath"/>) en devient un.
    /// </summary>
    private static void Readjust(string eventFolder, EventCustomization customization, string key, string currentPath, ImageAdjustment adjustment)
    {
        var adjust = adjustment.Clone().Normalize();
        if (customization.Images.TryGetValue(key, out var entry) && File.Exists(Path.Combine(FolderFor(eventFolder), entry.OriginalFile)))
        {
            entry.Adjustment = adjust;
            return;
        }
        KeepOriginal(eventFolder, customization, key, currentPath, adjust);
    }

    private static void ForgetOriginal(string eventFolder, EventCustomization customization, string key)
    {
        if (customization.Images.Remove(key, out var entry) && !string.IsNullOrWhiteSpace(entry.OriginalFile))
        {
            AtomicFile.TryDelete(Path.Combine(FolderFor(eventFolder), entry.OriginalFile));
        }
    }

    private static SKBitmap LoadOriginal(string eventFolder, AdjustedImage entry, int side) =>
        LayoutCompositor.LoadOriented(Path.Combine(FolderFor(eventFolder), entry.OriginalFile), side, side, 0)
        ?? throw new InvalidDataException("L'image d'origine est illisible ou a disparu : importez-la de nouveau.");

    private static SKImage RenderFromOriginal(string eventFolder, AdjustedImage entry, int width, int height, bool blurFill, SKColor? background = null)
    {
        // Décodée assez grande pour le zoom demandé (l'original fait 4000 px au plus).
        var side = (int)Math.Min(MaxOriginalSide, Math.Max(width, height) * Math.Max(1, entry.Adjustment.Zoom));
        using var source = LoadOriginal(eventFolder, entry, side);
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info) ?? throw new InvalidOperationException("Mémoire insuffisante.");
        surface.Canvas.Clear(background ?? SKColors.Transparent);
        ImageAdjuster.Draw(surface.Canvas, source, entry.Adjustment, width, height, blurFill);
        surface.Canvas.Flush();
        return surface.Snapshot();
    }

    /// <summary>Reprend toute la personnalisation d'un autre événement (réglages, fonds, logo et image d'accueil).</summary>
    public static EventCustomization CopyFrom(string sourceEventFolder, string targetEventFolder)
    {
        var source = Load(sourceEventFolder);
        var sourceFolder = FolderFor(sourceEventFolder);
        var targetFolder = FolderFor(targetEventFolder);
        Directory.CreateDirectory(targetFolder);
        DeleteOtherAttractFiles(targetFolder, source.AttractBackground);

        var files = source.Design.Backgrounds.Values.Append(source.Design.LogoFile).Append(source.AttractBackground)
            .Concat(source.Images.Values.Select(i => i.OriginalFile))
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f!)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var from = Path.Combine(sourceFolder, file);
            if (File.Exists(from)) File.Copy(from, Path.Combine(targetFolder, file), overwrite: true);
        }

        var copy = JsonDefaults.Clone(source);
        Save(targetEventFolder, copy);
        Logger.Information("Personnalisation copiée de {Source} vers {Target}", sourceEventFolder, targetEventFolder);
        return copy;
    }

    /// <summary>Taille de l'image telle qu'on la voit (orientation EXIF des photos d'appareil comprise).</summary>
    private static (int Width, int Height) ReadSize(string path)
    {
        using var codec = SKCodec.Create(path);
        if (codec == null) return (0, 0);
        var swap = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        return swap ? (codec.Info.Height, codec.Info.Width) : (codec.Info.Width, codec.Info.Height);
    }
}
