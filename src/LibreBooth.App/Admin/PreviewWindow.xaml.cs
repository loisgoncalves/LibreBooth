using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LibreBooth.App.Infrastructure;
using Serilog;

namespace LibreBooth.App.Admin;

/// <summary>
/// Aperçu agrandi d'une impression ou de l'écran d'accueil, sur tout l'écran de l'admin. L'image déjà calculée s'affiche
/// tout de suite ; si une version plus nette est demandée, elle la remplace dès qu'elle est prête.
/// </summary>
public partial class PreviewWindow : Window
{
    private static readonly ILogger _log = Log.ForContext<PreviewWindow>();

    private PreviewWindow(string title, ImageSource? image)
    {
        InitializeComponent();
        AdminTheme.Attach(this);
        // Attach() met le fond de la fenêtre : l'aperçu garde son fond sombre, en clair comme en sombre.
        SetResourceReference(BackgroundProperty, "Admin.Preview");
        TitleText.Text = title;
        PreviewImage.Source = image;
    }

    /// <summary>Ouvre l'aperçu agrandi et attend sa fermeture.</summary>
    /// <param name="sharper">Calcul d'une image plus grande (facultatif), fait pendant que l'aperçu est déjà affiché.</param>
    public static void ShowPreview(Window? owner, string title, ImageSource? image, Func<Task<ImageSource?>>? sharper = null)
    {
        var window = new PreviewWindow(title, image) { Owner = owner };
        if (sharper != null) window.Loaded += async (_, _) => await window.LoadSharperAsync(sharper);
        window.ShowDialog();
    }

    private async Task LoadSharperAsync(Func<Task<ImageSource?>> sharper)
    {
        BusyText.Visibility = Visibility.Visible;
        try
        {
            var image = await sharper();
            if (image != null && IsLoaded) PreviewImage.Source = image;
        }
        catch (Exception ex)
        {
            // L'aperçu déjà affiché reste : il est seulement moins net.
            _log.Warning(ex, "Aperçu agrandi en haute définition impossible");
        }
        finally
        {
            BusyText.Visibility = Visibility.Collapsed;
        }
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => Close();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
