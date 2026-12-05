using System.Text.Json.Serialization;

namespace LibreBooth.Core.Design;

/// <summary>Effet appliqué à une image importée (fond, logo, image d'accueil), jamais aux photos des invités.</summary>
public enum ImageEffect
{
    None,
    BlackAndWhite,
    Sepia,
}

/// <summary>
/// Réglages d'une image importée, depuis la 3.4.0 : cadrage (zoom, déplacement), rotation par quart de tour, miroir,
/// effet, et pour le logo un rognage libre. L'image d'origine est gardée : on peut les reprendre à tout moment.
/// </summary>
/// <remarks>
/// L'image est d'abord tournée (<see cref="Rotation"/>, sens des aiguilles d'une montre), puis retournée
/// (<see cref="Mirror"/>, gauche-droite). Les valeurs par défaut donnent le recadrage au centre d'avant la 3.4.0.
/// </remarks>
public sealed class ImageAdjustment
{
    public const double MinZoom = 0.3;
    public const double MaxZoom = 5;
    /// <summary>Déplacement maximal du centre de l'image, en largeurs (ou hauteurs) du cadre.</summary>
    public const double MaxOffset = 2;
    /// <summary>Plus petit rognage du logo, en part de l'image.</summary>
    public const double MinCrop = 0.02;

    /// <summary>1 : l'image couvre juste le cadre (recadrée au centre). Plus grand : zoom. Plus petit : image entière, entourée de flou.</summary>
    public double Zoom { get; set; } = 1;
    /// <summary>Déplacement du centre de l'image par rapport au centre du cadre, en part de la largeur du cadre.</summary>
    public double OffsetX { get; set; }
    /// <summary>Déplacement du centre de l'image par rapport au centre du cadre, en part de la hauteur du cadre.</summary>
    public double OffsetY { get; set; }
    /// <summary>0, 90, 180 ou 270 degrés, dans le sens des aiguilles d'une montre.</summary>
    public int Rotation { get; set; }
    public bool Mirror { get; set; }
    public ImageEffect Effect { get; set; } = ImageEffect.None;

    /// <summary>Rognage du logo, en part de l'image tournée et retournée (de 0 à 1).</summary>
    public double CropX { get; set; }
    public double CropY { get; set; }
    public double CropWidth { get; set; } = 1;
    public double CropHeight { get; set; } = 1;

    /// <summary>Les axes de l'image sont échangés (quart de tour).</summary>
    [JsonIgnore] public bool SwapsAxes => Rotation is 90 or 270;

    public ImageAdjustment Normalize()
    {
        Zoom = Finite(Zoom, 1, MinZoom, MaxZoom);
        OffsetX = Finite(OffsetX, 0, -MaxOffset, MaxOffset);
        OffsetY = Finite(OffsetY, 0, -MaxOffset, MaxOffset);
        Rotation = ((int)Math.Round(Rotation / 90.0) * 90 % 360 + 360) % 360;
        if (!Enum.IsDefined(Effect)) Effect = ImageEffect.None;
        CropWidth = Finite(CropWidth, 1, MinCrop, 1);
        CropHeight = Finite(CropHeight, 1, MinCrop, 1);
        CropX = Finite(CropX, 0, 0, 1 - CropWidth);
        CropY = Finite(CropY, 0, 0, 1 - CropHeight);
        return this;
    }

    public ImageAdjustment Clone() => (ImageAdjustment)MemberwiseClone();

    /// <summary>Quart de tour de l'image telle qu'on la voit (miroir compris) ; le rognage suit l'image.</summary>
    public void RotateClockwise()
    {
        // Miroir après rotation : tourner l'image vue vers la droite revient à tourner l'original vers la gauche.
        Rotation = (Rotation + (Mirror ? 270 : 90)) % 360;
        (CropX, CropY, CropWidth, CropHeight) = (1 - CropY - CropHeight, CropX, CropHeight, CropWidth);
        (OffsetX, OffsetY) = (0, 0);
        Normalize();
    }

    public void RotateCounterClockwise()
    {
        Rotation = (Rotation + (Mirror ? 90 : 270)) % 360;
        (CropX, CropY, CropWidth, CropHeight) = (CropY, 1 - CropX - CropWidth, CropHeight, CropWidth);
        (OffsetX, OffsetY) = (0, 0);
        Normalize();
    }

    /// <summary>Retourne l'image (gauche-droite) ; le rognage et le cadrage suivent.</summary>
    public void ToggleMirror()
    {
        Mirror = !Mirror;
        CropX = 1 - CropX - CropWidth;
        OffsetX = -OffsetX;
        Normalize();
    }

    private static double Finite(double value, double fallback, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

/// <summary>Image importée dont l'original est gardé, avec ses réglages (personnalisation.json).</summary>
public sealed class AdjustedImage
{
    /// <summary>Copie de l'image d'origine, dans le dossier de personnalisation.</summary>
    public string OriginalFile { get; set; } = "";
    public ImageAdjustment Adjustment { get; set; } = new();
}
