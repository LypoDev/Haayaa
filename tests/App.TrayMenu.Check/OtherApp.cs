using System.Drawing;
using System.Windows.Forms;

namespace Haayaa.TrayMenuCheck;

/// <summary>
/// Fenêtre d'une autre application : au premier plan avant le clic sur l'icône, et cible du « clic ailleurs ». Toujours
/// devant les fenêtres des autres programmes, pour que ces clics lui parviennent.
/// </summary>
internal sealed class OtherApp : IDisposable
{
    private static readonly Rectangle Bounds = new(60, 60, 420, 300);
    private static readonly Point Middle = new(Bounds.X + (Bounds.Width / 2), Bounds.Y + (Bounds.Height / 2));

    private readonly Thread _thread;
    private Form? _form;
    private IntPtr _handle;

    public OtherApp()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _form = new Form { Text = "Autre application", StartPosition = FormStartPosition.Manual, DesktopBounds = Bounds, TopMost = true };
            _form.Shown += (_, _) =>
            {
                _handle = _form.Handle;
                ready.Set();
            };
            Application.Run(_form);
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
    }

    /// <summary>
    /// Ferme ce que Windows affiche devant toutes les fenêtres. Le menu Démarrer est ouvert sur une machine Windows 11
    /// neuve, et un clic dedans lançait Edge en plein essai.
    /// </summary>
    public void Uncover()
    {
        for (var i = 0; Native.WindowAt(Middle) is var cover && cover != _handle; i++)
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

    public void Dispose()
    {
        _form?.BeginInvoke(_form.Close);
        _thread.Join(2000);
    }
}
