using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CameraTelephone;

/// <summary>Met les images du téléphone au format fixe de la webcam et l'alimente à 30 images/s.</summary>
public sealed class VirtualCamera : IDisposable
{
    private const string Library = "softcam.dll";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr scCreateCamera(int width, int height, float framerate);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void scDeleteCamera(IntPtr camera);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void scSendFrame(IntPtr camera, byte[] bits);

    private static readonly TimeSpan Stale = TimeSpan.FromSeconds(3);
    private readonly int _width, _height;
    private readonly byte[] _idle;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _arrived = new(false);
    private readonly Thread _composer, _sender;
    private volatile Tuple<byte[], int>? _incoming;
    private volatile byte[] _current;
    private long _lastFrame;
    private int _shown;

    public bool Fill { get; set; }
    public bool Mirror { get; set; }
    public string? Error { get; private set; }
    public int Width => _width;
    public int Height => _height;
    public byte[] Current => _current;
    public bool Live => _lastFrame != 0 && TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastFrame) < Stale;

    public VirtualCamera(int height)
    {
        _height = height;
        _width = height * 16 / 9;
        _idle = _current = DrawIdle();
        _composer = new Thread(Compose) { IsBackground = true, Name = "composition" };
        _sender = new Thread(Send) { IsBackground = true, Name = "webcam" };
        _composer.Start();
        _sender.Start();
    }

    public void Push(byte[] jpeg, int quarterTurns)
    {
        _incoming = Tuple.Create(jpeg, quarterTurns); // une image non traitée est remplacée
        _arrived.Set();
    }

    /// <summary>Images prêtes pour la webcam depuis le dernier appel.</summary>
    public int TakeCount() => Interlocked.Exchange(ref _shown, 0);

    public void Clear() => _lastFrame = 0;

    private void Compose()
    {
        while (!_stop.IsCancellationRequested)
        {
            _arrived.WaitOne(500);
            var next = Interlocked.Exchange(ref _incoming!, null);
            if (next is null) continue;
            try
            {
                _current = Fit(next.Item1, next.Item2);
                _lastFrame = Environment.TickCount64;
                Interlocked.Increment(ref _shown);
            }
            catch (Exception e) when (e is ArgumentException or ExternalException or OutOfMemoryException)
            {
                Log.Write("Image ignorée : " + e.Message);
            }
        }
    }

    private byte[] Fit(byte[] jpeg, int quarterTurns)
    {
        using var source = new Bitmap(new MemoryStream(jpeg));
        var turn = (quarterTurns, Mirror) switch
        {
            (0, false) => RotateFlipType.RotateNoneFlipNone,
            (1, false) => RotateFlipType.Rotate90FlipNone,
            (2, false) => RotateFlipType.Rotate180FlipNone,
            (_, false) => RotateFlipType.Rotate270FlipNone,
            (0, true) => RotateFlipType.RotateNoneFlipX,
            (1, true) => RotateFlipType.Rotate90FlipX,
            (2, true) => RotateFlipType.Rotate180FlipX,
            (_, true) => RotateFlipType.Rotate270FlipX,
        };
        if (turn != RotateFlipType.RotateNoneFlipNone) source.RotateFlip(turn);

        double sx = (double)_width / source.Width, sy = (double)_height / source.Height;
        var scale = Fill ? Math.Max(sx, sy) : Math.Min(sx, sy);
        int w = (int)Math.Round(source.Width * scale), h = (int)Math.Round(source.Height * scale);
        return Render(g =>
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(source, new Rectangle((_width - w) / 2, (_height - h) / 2, w, h));
        });
    }

    private byte[] DrawIdle() => Render(g =>
    {
        g.Clear(Color.FromArgb(22, 26, 33));
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var font = new Font("Segoe UI", _height / 18f, GraphicsUnit.Pixel);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("En attente du téléphone…", font, Brushes.Gainsboro, new RectangleF(0, 0, _width, _height), center);
    });

    private byte[] Render(Action<Graphics> draw)
    {
        using var target = new Bitmap(_width, _height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(target)) draw(g);
        var data = target.LockBits(new Rectangle(0, 0, _width, _height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            // Largeurs multiples de 4 : aucune marge en fin de ligne.
            var pixels = new byte[_width * _height * 3];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return pixels;
        }
        finally { target.UnlockBits(data); }
    }

    private void Send()
    {
        while (!_stop.IsCancellationRequested)
        {
            var camera = IntPtr.Zero;
            try { camera = scCreateCamera(_width, _height, 30); }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                Error = "La webcam virtuelle manque : réinstallez Caméra Téléphone.";
                Log.Write(e.Message);
                return;
            }
            if (camera == IntPtr.Zero)
            {
                Error = "La webcam virtuelle est déjà utilisée.";
                _stop.Token.WaitHandle.WaitOne(2000);
                continue;
            }
            Error = null;
            while (!_stop.IsCancellationRequested)
            {
                if (!Live) _current = _idle;
                scSendFrame(camera, _current); // attend le bon moment pour tenir 30 images/s
            }
            scDeleteCamera(camera);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _arrived.Set();
        _composer.Join(2000);
        _sender.Join(2000);
    }
}
