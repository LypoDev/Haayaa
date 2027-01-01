using System.Drawing;
using System.Windows.Forms;

namespace Haayaa.TrayMenuCheck;

/// <summary>
/// Fenêtre d'une autre application : au premier plan avant le clic sur l'icône, et cible du « clic ailleurs ». Toujours
/// devant les fenêtres des autres programmes, et au-dessus des menus, pour que ces clics lui parviennent.
/// </summary>
internal sealed class OtherApp : IDisposable
{
    private static readonly Rectangle Bounds = new(60, 40, 420, 150);
    private static readonly Point Middle = new(Bounds.X + (Bounds.Width / 2), Bounds.Y + (Bounds.Height / 2));

    private readonly Thread _thread;
    private readonly Form _form = new() { Text = "Autre application", StartPosition = FormStartPosition.Manual, DesktopBounds = Bounds, TopMost = true };
    private NotifyIcon? _icon;
    private bool _closing;

    public OtherApp()
    {
        using var ready = new ManualResetEventSlim();
        _form.Shown += (_, _) =>
        {
            Handle = _form.Handle;
            ready.Set();
        };
        _form.FormClosing += OnClosing;
        _thread = new Thread(() => Application.Run(_form)) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
    }

    public IntPtr Handle { get; private set; }

    /// <summary>Pose une question avant de se fermer, comme une application qui a un travail à enregistrer.</summary>
    public bool AsksBeforeClosing { get; set; }

    /// <summary>Menu de l'icône de notification (<see cref="ShowTrayIcon"/>) ouvert.</summary>
    public bool TrayMenuOpen { get; private set; }

    /// <summary>
    /// Ferme ce que Windows affiche devant toutes les fenêtres. Le menu Démarrer est ouvert sur une machine Windows 11
    /// neuve, et un clic dedans lançait Edge en plein essai.
    /// </summary>
    public void Uncover()
    {
        for (var i = 0; Native.WindowAt(Middle.X, Middle.Y) is var cover && cover != Handle; i++)
        {
            if (i == 5)
            {
                throw new InvalidOperationException($"la fenêtre d'essai reste couverte par {Native.Describe(cover)}");
            }

            Console.WriteLine($"Fenêtre d'essai couverte par {Native.Describe(cover)} : Échap");
            Native.Press(Native.VK_ESCAPE);
            Thread.Sleep(500);
        }
    }

    public void Click()
    {
        Native.Click(Middle.X, Middle.Y);
        Thread.Sleep(400);
    }

    /// <summary>Réduite, pour laisser la place aux fenêtres de Haayaa.</summary>
    public void Minimize() => _form.Invoke(() => _form.WindowState = FormWindowState.Minimized);

    /// <summary>Agrandie, et derrière le dock comme toute application.</summary>
    public void Maximize() => _form.Invoke(() =>
    {
        _form.TopMost = false;
        _form.WindowState = FormWindowState.Maximized;
    });

    public void FillScreen() => _form.Invoke(() =>
    {
        _form.FormBorderStyle = FormBorderStyle.None;
        _form.Bounds = Screen.PrimaryScreen!.Bounds;
    });

    /// <summary>Taille de départ.</summary>
    public void Restore() => _form.Invoke(() =>
    {
        _form.FormBorderStyle = FormBorderStyle.Sizable;
        _form.WindowState = FormWindowState.Normal;
        _form.DesktopBounds = Bounds;
        _form.TopMost = true;
    });

    /// <summary>Ajoute une icône de notification, avec un menu.</summary>
    public void ShowTrayIcon(string name) => _form.Invoke(() =>
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Première entrée");
        menu.Items.Add("Seconde entrée");
        menu.Opened += (_, _) => TrayMenuOpen = true;
        menu.Closed += (_, _) => TrayMenuOpen = false;
        _icon = new NotifyIcon { Icon = SystemIcons.Information, Text = name, ContextMenuStrip = menu, Visible = true };
    });

    public void Dispose()
    {
        _closing = true;
        _form.BeginInvoke(() =>
        {
            _icon?.Dispose();
            _form.Close();
        });
        _thread.Join(2000);
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        e.Cancel = !_closing;
        if (AsksBeforeClosing)
        {
            MessageBox.Show(_form, "Enregistrer ?", _form.Text, MessageBoxButtons.YesNoCancel);
        }
    }
}
