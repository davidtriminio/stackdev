using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StackDev.Gui;

/// <summary>The one question of «Actualizar API»: update the code only, or take the local SQLite database and files along.</summary>
public static class UpdateDialogs
{
    private static Brush P(string key) => ServerDialogs.P(key);

    /// <summary>
    /// Null when cancelled; otherwise whether the SQLite database and the uploads go too. The checkbox appears only when the
    /// project uses SQLite, and is off: updating the code must never replace the server's data by accident.
    /// </summary>
    public static bool? Choose(Window? owner, string service, string server, bool offerDatabase)
    {
        var w = ServerDialogs.Base(owner, $"Actualizar {service}", 600);
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock
        {
            Text = $"Sube el código nuevo de tu API a «{server}» y la reinicia.", FontSize = 14, Foreground = P("TextBrush"),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        root.Children.Add(new TextBlock
        {
            Text = "No toca el .env ni los datos del servidor. Si la versión nueva no arranca, vuelve sola a la anterior.",
            FontSize = 11.5, Foreground = P("MutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
        });

        var withData = new CheckBox
        {
            Content = "También llevar mi base SQLite y mis archivos (uploads)", Foreground = P("TextBrush"), Margin = new Thickness(0, 0, 0, 4),
            Visibility = offerDatabase ? Visibility.Visible : Visibility.Collapsed,
        };
        root.Children.Add(withData);
        root.Children.Add(new TextBlock
        {
            Text = "Reemplaza la base del servidor por la tuya (queda una copia) y pedirá que escribas el nombre del servicio. Los archivos que ya existen no se sobrescriben.",
            FontSize = 11, Foreground = P("MutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 0, 0, 12),
            Visibility = offerDatabase ? Visibility.Visible : Visibility.Collapsed,
        });

        bool? result = null;
        var ok = ServerDialogs.Button("Actualizar", true);
        var cancel = ServerDialogs.Button("Cancelar", false);
        ok.Click += (_, _) => { result = withData.IsChecked == true; w.Close(); };
        cancel.Click += (_, _) => w.Close();
        root.Children.Add(ServerDialogs.ButtonRow(cancel, ok));
        w.Content = root;
        w.ShowDialog();
        return result;
    }
}
