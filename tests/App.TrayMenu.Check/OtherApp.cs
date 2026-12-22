using System.Drawing;
using System.Windows.Forms;

namespace Haayaa.TrayMenuCheck;

/// <summary>Fenêtre d'une autre application : au premier plan avant le clic sur l'icône, et cible du « clic ailleurs ».</summary>
internal sealed class OtherApp : IDisposable
{
    private static readonly Rectangle Bounds = new(60, 60, 420, 300);

    private readonly Thread _thread;
    private Form? _form;

    public OtherApp()
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _form = new Form { Text = "Autre application", StartPosition = FormStartPosition.Manual, DesktopBounds = Bounds };
            _form.Shown += (_, _) => ready.Set();
            Application.Run(_form);
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
    }

    public void Click()
    {
        Native.Click(Bounds.X + (Bounds.Width / 2), Bounds.Y + (Bounds.Height / 2));
        Thread.Sleep(400);
    }

    public void Dispose()
    {
        _form?.BeginInvoke(_form.Close);
        _thread.Join(2000);
    }
}
