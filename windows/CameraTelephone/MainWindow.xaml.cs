using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CameraTelephone;

public partial class MainWindow : Window
{
    private const string CameraName = "Camera Telephone";
    private readonly Settings _settings = Settings.Load();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly string? _givenCode;
    private readonly bool _ready;
    private VirtualCamera _camera;
    private CancellationTokenSource? _session;
    private PhoneLink? _link;
    private PhoneState? _state;
    private string _message = "Choisissez un téléphone.";
    private bool _problem;
    private string _phoneName = "";
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private WriteableBitmap? _picture;
    private byte[]? _drawn;
    private int _fps, _drawings, _liveSeconds;

    public MainWindow(string? address, string? code)
    {
        InitializeComponent();
        _givenCode = code;
        _camera = NewCamera();
        FillBox.IsChecked = _settings.Fill;
        MirrorBox.IsChecked = _settings.Mirror;
        QualityBox.SelectedIndex = _settings.Height == 1080 ? 1 : 0;
        AddressBox.Text = address ?? _settings.LastAddress;
        _ready = true;

        PhoneList.SelectionChanged += (_, _) => { if (PhoneList.SelectedItem is not null) AddressBox.Text = ""; };
        AddressBox.TextChanged += (_, _) => { if (AddressBox.Text.Length > 0) PhoneList.SelectedItem = null; };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => { _session?.Cancel(); _camera.Dispose(); };
        Loaded += async (_, _) =>
        {
            if (address is not null) Connect(new WifiTarget(address, address));
            else await ListUsbAsync();
        };
    }

    private VirtualCamera NewCamera() => new(_settings.Height == 1080 ? 1080 : 720)
    {
        Fill = _settings.Fill, Mirror = _settings.Mirror,
    };

    private void Say(string text, bool problem = false) { _message = text; _problem = problem; }

    // ---------------------------------------------------------------- recherche

    private async Task<string?> ListUsbAsync()
    {
        AdbButton.Visibility = AndroidUsbTarget.FindAdb() is null ? Visibility.Visible : Visibility.Collapsed;
        string? hint = null;
        var found = new List<Target>();
        try { (found, hint) = await AndroidUsbTarget.ListAsync(default); }
        catch (IOException e) { hint = e.Message; }
        found.AddRange(await IPhoneUsbTarget.ListAsync(default));
        PhoneList.ItemsSource = found;
        if (found.Count > 0) PhoneList.SelectedIndex = 0;
        return hint;
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        SearchButton.IsEnabled = false;
        SearchButton.Content = "Recherche…";
        try
        {
            var hint = await ListUsbAsync();
            var found = ((List<Target>)PhoneList.ItemsSource).Concat(await WifiTarget.ScanAsync(default)).ToList();
            PhoneList.ItemsSource = found;
            if (found.Count > 0) PhoneList.SelectedIndex = 0;
            if (_session is null)
            {
                if (hint is not null) Say(hint, true);
                else if (found.Count == 0) Say("Aucun téléphone trouvé. Même Wi-Fi ? App ouverte sur le téléphone ?", true);
                else Say("Choisissez un téléphone, puis Connecter.");
            }
        }
        finally
        {
            SearchButton.IsEnabled = true;
            SearchButton.Content = "Rechercher";
        }
    }

    private async void Adb_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "La connexion par câble d'un Android utilise adb, l'outil gratuit de Google (environ 8 Mo).\n\n" +
            "Le télécharger depuis dl.google.com ? Ses conditions : developer.android.com/studio/terms",
            "USB pour Android", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        AdbButton.IsEnabled = false;
        Say("Téléchargement de l'outil USB…");
        try
        {
            await AndroidUsbTarget.DownloadAdbAsync();
            Say("USB prêt. Activez le débogage USB sur l'Android, branchez-le, puis Rechercher.");
            await ListUsbAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            Say("Téléchargement impossible : " + ex.Message, true);
        }
        finally { AdbButton.IsEnabled = true; }
    }

    // ---------------------------------------------------------------- liaison

    private void Phone_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_session is null && PhoneList.SelectedItem is Target target) Connect(target);
    }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not null) { _session.Cancel(); return; }
        var address = AddressBox.Text.Trim();
        if (address.Length > 0) Connect(new WifiTarget(address, address));
        else if (PhoneList.SelectedItem is Target target) Connect(target);
        else Say("Choisissez un téléphone ou tapez son adresse.", true);
    }

    private async void Connect(Target target)
    {
        var session = _session = new CancellationTokenSource();
        ConnectButton.Content = "Déconnecter";
        Say($"Connexion à {target.Label}…");
        try
        {
            while (!session.IsCancellationRequested)
            {
                try
                {
                    await using var stream = await target.OpenAsync(session.Token);
                    var link = new PhoneLink(stream);
                    link.Frame += (jpeg, turns) => _camera.Push(jpeg, turns);
                    link.State += state => Dispatcher.BeginInvoke(() => _state = state);
                    await link.RunAsync(GetCode, Environment.MachineName, hello => Connected(link, target, hello), session.Token);
                }
                catch (LinkException e) when (e.Fatal) { Say(e.Message, true); break; }
                catch (Exception e) when (e is IOException or SocketException)
                {
                    Log.Write($"{target.Label} : {e.Message}");
                    Say("Téléphone injoignable, nouvel essai… Gardez l'app ouverte à l'écran.", true);
                }
                _link = null;
                _state = null;
                await Task.Delay(1500, session.Token);
            }
        }
        catch (OperationCanceledException) { Say("Déconnecté."); }
        finally
        {
            _link = null;
            _state = null;
            _session = null;
            _camera.Clear();
            ConnectButton.Content = "Connecter";
        }
    }

    private string? GetCode(Hello hello)
    {
        if (_givenCode is not null) return _givenCode;
        if (_settings.Codes.TryGetValue(hello.Id, out var known))
        {
            _settings.Codes.Remove(hello.Id); // remis à la réussite ; sinon on le redemandera
            _pendingCode = known;
            return known;
        }
        return _pendingCode = CodeDialog.Ask(this, hello.Name);
    }

    private string? _pendingCode;

    private void Connected(PhoneLink link, Target target, Hello hello)
    {
        _link = link;
        _phoneName = hello.Name;
        if (_pendingCode is not null) _settings.Codes[hello.Id] = _pendingCode;
        if (target is WifiTarget wifi) _settings.LastAddress = wifi.Address;
        _settings.Save();
        Log.Write("Connecté à " + hello.Name);
        Say("Connecté, en attente de l'image…");
        Control(new { height = _camera.Height });
    }

    private async void Control(object change)
    {
        try { if (_link is { } link) await link.ControlAsync(change); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { Log.Write(e.Message); }
    }

    // ---------------------------------------------------------------- réglages

    private void Flip_Click(object sender, RoutedEventArgs e) =>
        Control(new { facing = _state?.Facing == "front" ? "back" : "front" });

    private void Torch_Click(object sender, RoutedEventArgs e) => Control(new { torch = _state?.Torch != true });

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        _camera.Fill = _settings.Fill = FillBox.IsChecked == true;
        _camera.Mirror = _settings.Mirror = MirrorBox.IsChecked == true;
        _settings.Save();
    }

    private void Quality_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || QualityBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _settings.Height = int.Parse(tag);
        _settings.Save();
        _camera.Dispose();
        _camera = NewCamera();
        Control(new { height = _settings.Height });
    }

    private void Refresh()
    {
        var pixels = _camera.Current;
        if (!ReferenceEquals(pixels, _drawn) && WindowState != WindowState.Minimized)
        {
            _drawn = pixels;
            _drawings++;
            if (_picture?.PixelHeight != _camera.Height)
                Preview.Source = _picture = new WriteableBitmap(_camera.Width, _camera.Height, 96, 96, PixelFormats.Bgr24, null);
            _picture.WritePixels(new Int32Rect(0, 0, _camera.Width, _camera.Height), pixels, _camera.Width * 3, 0);
        }
        if (_clock.ElapsedMilliseconds >= 1000)
        {
            _fps = (int)Math.Round(_camera.TakeCount() * 1000.0 / _clock.ElapsedMilliseconds);
            _clock.Restart();
            _liveSeconds = _link is not null && _camera.Live ? _liveSeconds + 1 : 0;
            if (_liveSeconds == 5) Log.Write($"Fluidité : webcam {_fps}/s, aperçu {_drawings}/s, {_camera.Height}p");
            _drawings = 0;
        }
        FlipButton.IsEnabled = _link is not null;
        TorchButton.IsEnabled = _state?.HasTorch == true;
        TorchButton.Content = _state?.Torch == true ? "Éteindre la lampe" : "Lampe";

        var (text, color) = (_message, _problem ? "#B91C1C" : "#374151");
        if (_camera.Error is { } error) (text, color) = (error, "#B91C1C");
        else if (_link is not null && _camera.Live)
            (text, color) = ($"{_phoneName} en direct, {_fps} images/s. Dans Zoom, Teams ou Meet, choisissez la caméra « {CameraName} ».", "#15803D");
        if (StatusText.Text != text) StatusText.Text = text;
        StatusText.Foreground = (Brush)new BrushConverter().ConvertFromString(color)!;
    }
}

internal static class CodeDialog
{
    public static string? Ask(Window owner, string phone)
    {
        var box = new TextBox { MaxLength = 6, FontSize = 24, Padding = new(8), Margin = new(0, 10, 0, 14) };
        var ok = new Button { Content = "Associer", IsDefault = true, Style = (Style)owner.FindResource("Primary") };
        var label = new TextBlock { Text = $"Code à 6 chiffres affiché sur {phone} :", TextWrapping = TextWrapping.Wrap };
        System.Windows.Automation.AutomationProperties.SetLabeledBy(box, label);
        var window = new Window
        {
            Owner = owner, Title = "Associer le téléphone", Width = 340, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = owner.FontFamily, FontSize = 14,
            Content = new StackPanel { Margin = new(20), Children = { label, box, ok } },
        };
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        ok.Click += (_, _) => { if (box.Text.Trim().Length == 6) window.DialogResult = true; else box.Focus(); };
        window.Loaded += (_, _) => box.Focus();
        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }
}
