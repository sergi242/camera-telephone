using System.Windows;

namespace CameraTelephone;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, "CameraTelephone.Instance", out var first);
        if (!first)
        {
            MessageBox.Show("Caméra Téléphone est déjà ouverte.", "Caméra Téléphone");
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, args) => Log.Write(args.Exception.ToString());
        // --connect <adresse> --code <code> : connexion directe, pour un raccourci ou un test.
        string? Option(string name)
        {
            var i = Array.IndexOf(e.Args, name);
            return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        }
        new MainWindow(Option("--connect"), Option("--code")).Show();
    }
}
