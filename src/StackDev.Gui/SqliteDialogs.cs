using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StackDev.Core.Deploy;

namespace StackDev.Gui;

/// <summary>Windows of «Importar mi base SQLite y archivos»: which file, what will happen (confirmed by typing the service name) and how it ended.</summary>
public static class SqliteDialogs
{
    private static Brush P(string key) => ServerDialogs.P(key);

    private static TextBlock Muted(string text, double size = 11.5) => new()
    {
        Text = text, FontSize = size, Foreground = P("MutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
    };

    private static TextBlock Body(string text, double size = 13) => new()
    {
        Text = text, FontSize = size, Foreground = P("TextBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
    };

    private static string Size(long bytes) => bytes >= 1048576 ? $"{bytes / 1048576.0:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    /// <summary>Which database to import: what was found (with size and date) or another file. Null when cancelled.</summary>
    public static SqliteCandidate? PickDatabase(Window? owner, IReadOnlyList<SqliteCandidate> found)
    {
        var w = ServerDialogs.Base(owner, "Elegir la base de datos local", 640);
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(Body("¿Qué base SQLite llevo al servidor?", 14));
        root.Children.Add(Muted("Esto es lo que encontré en tu API. Solo la leo: trabajo con una copia temporal y tu archivo no se toca."));

        var options = new List<SqliteCandidate>(found);
        var list = new StackPanel();
        var radios = new List<RadioButton>();
        void Redraw(SqliteCandidate? select)
        {
            list.Children.Clear();
            radios.Clear();
            foreach (var c in options)
            {
                var rb = new RadioButton
                {
                    GroupName = "db", Tag = c, IsEnabled = c.Exists, Margin = new Thickness(0, 0, 0, 8), Foreground = P("TextBrush"),
                    Content = new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = c.Exists
                            ? $"{c.Path}\n{Size(c.Bytes)}  ·  modificada {c.Modified:yyyy-MM-dd HH:mm}  ·  {c.Source}"
                            : $"{c.Path}\nno existe  ·  {c.Source}",
                    },
                };
                rb.IsChecked = select is not null ? c.Path == select.Path : radios.Count == 0 && c.Exists;
                radios.Add(rb);
                list.Children.Add(rb);
            }
            if (radios.Count == 0) list.Children.Add(Muted("No encontré ninguna base SQLite en el proyecto. Elige el archivo a mano."));
            if (radios.All(r => r.IsChecked != true) && radios.FirstOrDefault(r => r.IsEnabled) is { } first) first.IsChecked = true;
        }
        Redraw(null);
        root.Children.Add(list);

        var other = new Button { Content = "Elegir otro archivo…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
        other.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Elige la base SQLite", Filter = "Bases SQLite (*.db;*.sqlite;*.sqlite3)|*.db;*.sqlite;*.sqlite3|Todos los archivos|*.*", CheckFileExists = true };
            if (dlg.ShowDialog(w) != true) return;
            var fi = new System.IO.FileInfo(dlg.FileName);
            var chosen = new SqliteCandidate(fi.FullName, true, fi.Length, fi.LastWriteTime, "elegida por ti");
            options.RemoveAll(c => c.Path.Equals(chosen.Path, StringComparison.OrdinalIgnoreCase));
            options.Insert(0, chosen);
            Redraw(chosen);
        };
        root.Children.Add(other);

        SqliteCandidate? result = null;
        var ok = ServerDialogs.Button("Continuar", true);
        var cancel = ServerDialogs.Button("Cancelar", false);
        ok.Click += (_, _) => { result = radios.FirstOrDefault(r => r.IsChecked == true)?.Tag as SqliteCandidate; if (result is not null) w.Close(); };
        cancel.Click += (_, _) => w.Close();
        root.Children.Add(ServerDialogs.ButtonRow(cancel, ok));
        w.Content = root;
        w.ShowDialog();
        return result;
    }

    /// <summary>The whole plan and the warnings, and the name of the service to type before anything is sent. True when confirmed.</summary>
    public static bool Confirm(Window? owner, IReadOnlyList<string> lines, string service)
    {
        var w = ServerDialogs.Base(owner, "Confirmar la importación", 760);
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(Body($"Vas a reemplazar la base de datos de «{service}» en el servidor", 15));
        var text = new TextBox
        {
            Text = string.Join("\n", lines), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, MinHeight = 240, MaxHeight = 380, Margin = new Thickness(0, 0, 0, 10),
        };
        root.Children.Add(text);
        root.Children.Add(new TextBlock { Text = $"Para confirmar, escribe el nombre del servicio: {service}", Foreground = P("MutedBrush"), FontSize = 11.5, Margin = new Thickness(0, 6, 0, 3) });
        var box = new TextBox();
        root.Children.Add(box);

        var ok = ServerDialogs.Button("Importar", true);
        ok.IsEnabled = false;
        var cancel = ServerDialogs.Button("Cancelar", false);
        box.TextChanged += (_, _) => ok.IsEnabled = box.Text.Trim() == service;
        var result = false;
        ok.Click += (_, _) => { result = true; w.Close(); };
        cancel.Click += (_, _) => w.Close();
        root.Children.Add(ServerDialogs.ButtonRow(cancel, ok));
        w.Content = root;
        w.Loaded += (_, _) => box.Focus();
        w.ShowDialog();
        return result;
    }

    /// <summary>How it ended: what was done, the check, and the public address of an imported image to open.</summary>
    public static void Result(Window? owner, SqliteImportOutcome o)
    {
        var w = ServerDialogs.Base(owner, o.Ok ? "Importación terminada" : "La importación no se completó", 640);
        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(Body(o.Ok ? "Tu base y tus archivos están en el servidor" : o.Message, o.Ok ? 15 : 13));
        if (o.Ok)
        {
            root.Children.Add(Body($"· {o.RowsRewritten} fila(s) con direcciones reescritas\n· {o.UploadsAdded} archivo(s) nuevos subidos, {o.UploadsKept} que ya estaban se dejaron como estaban" +
                                   (o.BackupId is null ? "" : $"\n· La base anterior del servidor quedó guardada (copia db-{o.BackupId}) en la carpeta de respaldos del servicio")));
            root.Children.Add(new TextBlock
            {
                Text = (o.Verified ? "✔ " : "⚠ ") + (o.VerifyMessage ?? ""), Foreground = o.Verified ? P("OkBrush") : P("WarnBrush"), FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            });
            if (o.Remaining is { Count: > 0 } left)
                root.Children.Add(new TextBlock
                {
                    Text = "⚠ Siguen diciendo «localhost»: " + string.Join(", ", left.Select(r => $"{r.Table}.{r.Column} ({r.Rows})")),
                    Foreground = P("WarnBrush"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
                });
            if (o.SampleUrl is { } url)
            {
                root.Children.Add(Muted("Una imagen importada, para abrirla y ver que se ve:"));
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var box = new TextBox { Text = url, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
                var open = ServerDialogs.Button("Abrir", false);
                open.IsCancel = false;
                open.Margin = new Thickness(8, 0, 0, 0);
                open.Click += (_, _) =>
                {
                    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                };
                Grid.SetColumn(open, 1);
                row.Children.Add(box);
                row.Children.Add(open);
                root.Children.Add(row);
            }
        }
        var done = ServerDialogs.Button("Cerrar", true);
        done.Click += (_, _) => w.Close();
        root.Children.Add(ServerDialogs.ButtonRow(done));
        w.Content = root;
        w.ShowDialog();
    }
}
