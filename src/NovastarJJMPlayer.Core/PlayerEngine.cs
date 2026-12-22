using System.Diagnostics;

namespace NovastarJJMPlayer.Core;

public sealed class PlayerEngine : IDisposable
{
    public const int MaxPanelSide = 512;
    public const string LivePictureMessage =
        "The MRV416 picture stream is the private format a NovaStar sending card puts on the cable. This player can find the card and run its built-in red, green, blue, white, line, and gray patterns. It cannot send an image or a video to the card.";

    private readonly object _gate = new();
    private IFrameLink? _link;
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private VideoDecoder? _video;
    private CancellationTokenSource? _videoStop;
    private Task? _videoReader;
    private byte[] _frame = new byte[128 * 64 * 3];
    private DateTime _rateWindowStart = DateTime.UtcNow;
    private int _rateWindowFrames;
    private string? _mediaPath;
    private string _mediaKind = "";
    private bool _videoLoop = true;
    private byte[]? _imagePixels;
    private int _sourceWidth;
    private int _sourceHeight;
    private byte[]? _videoFrame;
    private int _videoWidth;
    private int _videoHeight;
    private PanelRect _layout = new(0, 0, 128, 64);
    private byte _serial;
    private string _hardwarePattern = "";
    private string _appliedPattern = "";
    private int _appliedBrightness = -1;
    private byte _dest = 0x00;
    private byte _port = 0x00;
    private ushort _writeCard = 0;

    public bool Connected { get; private set; }
    public bool Simulating { get; private set; }
    public string Iface { get; private set; } = "";
    public int Width { get; private set; } = 128;
    public int Height { get; private set; } = 64;
    public int Brightness { get; private set; } = 180;
    public string ColorOrder { get; private set; } = "RGB";
    public int Fps { get; private set; } = 20;
    public string FitMode { get; private set; } = "cover";
    public PanelRect MediaLayout
    {
        get { lock (_gate) return _layout; }
    }
    public bool CanEditLayout
    {
        get { lock (_gate) return _mediaKind is "image" or "video"; }
    }
    public string Source { get; private set; } = "Idle";
    public bool Sending { get; private set; }
    public int FramesSent { get; private set; }
    public int MeasuredFps { get; private set; }
    public int LastSendMs { get; private set; }
    public string LastError { get; private set; } = "";
    public IReadOnlyList<ReceiverInfo> Cards { get; private set; } = [];
    public int LastProbePackets { get; private set; }
    public int LastRawPackets { get; private set; }

    public byte[] CopyFrame()
    {
        lock (_gate)
            return (byte[])_frame.Clone();
    }

    public IReadOnlyList<ReceiverInfo> Discover(string iface, bool simulate)
    {
        IFrameLink link;
        List<ReceiverInfo> cards;
        if (simulate)
        {
            link = new SimulatedLink();
            cards =
            [
                new ReceiverInfo(0, 0x4160, "practice", 256, 128)
            ];
        }
        else
        {
            if (string.IsNullOrWhiteSpace(iface))
                throw new TransportException("Choose the Ethernet port that is cabled to the receiving card.");
            link = FrameTransport.Open(iface);
            try
            {
                cards = Probe(link);
            }
            catch
            {
                link.Dispose();
                throw;
            }
        }

        StopOutput();
        CloseLink();
        lock (_gate)
        {
            _link = link;
            Connected = true;
            Simulating = simulate;
            Iface = simulate ? "simulation" : iface;
            Cards = cards;
            LastError = "";
            FramesSent = 0;
            MeasuredFps = 0;
            LastSendMs = 0;
            _rateWindowFrames = 0;
            _rateWindowStart = DateTime.UtcNow;
            _hardwarePattern = "";
            _appliedPattern = "";
            _appliedBrightness = -1;
            if (cards.Count > 0)
            {
                var width = cards.Max(card => card.Width);
                var height = cards.Max(card => card.Height);
                if (width is > 0 and <= MaxPanelSide && height is > 0 and <= MaxPanelSide)
                    ResizeLocked(width, height);
            }

            Source = simulate ? "Practice card ready" : cards.Count > 0 ? "Card found" : "No card answered";
            if (!simulate && cards.Count == 0)
                LastError = FrameTransport.NoCardMessage(LastProbePackets, LastRawPackets, FrameTransport.DescribeLink(iface));
        }

        return cards;
    }

    public void Configure(int? width = null, int? height = null, int? brightness = null, string? colorOrder = null, int? fps = null)
    {
        var resized = false;
        var brightnessChanged = false;
        lock (_gate)
        {
            if (width is not null || height is not null)
                resized = ResizeLocked(width ?? Width, height ?? Height);
            if (brightness is not null)
            {
                var next = Math.Clamp(brightness.Value, 0, 255);
                brightnessChanged = next != Brightness;
                Brightness = next;
            }
            if (colorOrder is not null)
            {
                var order = colorOrder.ToUpperInvariant();
                if (Array.IndexOf(Protocol.ColorOrders, order) < 0)
                    throw new ArgumentException("Unknown color order.");
                ColorOrder = order;
            }
            if (fps is not null)
                Fps = Math.Clamp(fps.Value, 1, 60);
        }

        if (resized)
            RefitMedia();
        if (brightnessChanged)
            PushBrightness();
    }

    public void SetFit(string mode)
    {
        var fit = NormalizeFit(mode);
        lock (_gate)
        {
            FitMode = fit;
            if (_mediaKind is "image" or "video")
                _layout = PanelLayout.Preset(fit, _sourceWidth, _sourceHeight, Width, Height);
        }
        ComposeMedia();
    }

    public void SetMediaLayout(PanelRect layout)
    {
        lock (_gate)
        {
            if (_mediaKind is not "image" and not "video")
                return;
            _layout = PanelLayout.Clamp(layout, Width, Height);
        }
        ComposeMedia();
    }

    public void ShowPattern(string name)
    {
        lock (_gate)
        {
            CloseVideoLocked();
            ClearMediaLocked();
            _mediaPath = null;
            _mediaKind = "pattern";
            _hardwarePattern = name;
            _layout = new PanelRect(0, 0, Width, Height);
            _frame = Patterns.Render(name, Width, Height);
            Source = $"Pattern · {name}";
        }
        EnsureOutput();
    }

    public void ShowImage(string path, string mode)
    {
        var image = PanelMedia.LoadImage(path);
        lock (_gate)
        {
            CloseVideoLocked();
            _mediaPath = path;
            _mediaKind = "image";
            _hardwarePattern = "";
            FitMode = NormalizeFit(mode);
            _imagePixels = image.Data;
            _sourceWidth = image.Width;
            _sourceHeight = image.Height;
            _layout = PanelLayout.Preset(FitMode, _sourceWidth, _sourceHeight, Width, Height);
            _frame = PanelMedia.Compose(_imagePixels, _sourceWidth, _sourceHeight, Width, Height, _layout, FitMode);
            Source = "Image";
        }
        EnsureOutput();
    }

    public void ShowVideo(string path, bool loop, string mode)
    {
        lock (_gate)
        {
            CloseVideoLocked();
            _mediaPath = path;
            _mediaKind = "video";
            _hardwarePattern = "";
            _videoLoop = loop;
            FitMode = NormalizeFit(mode);
            _imagePixels = null;
            _video = new VideoDecoder(path, Fps, loop);
            _videoWidth = _video.Width;
            _videoHeight = _video.Height;
            _sourceWidth = _videoWidth;
            _sourceHeight = _videoHeight;
            _videoFrame = null;
            _layout = PanelLayout.Preset(FitMode, _sourceWidth, _sourceHeight, Width, Height);
            if (_frame.Length != Width * Height * 3)
                _frame = new byte[Width * Height * 3];
            Source = "Video";
            StartVideoReaderLocked();
        }
        EnsureOutput();
    }

    public void Blank() => ShowPattern("black");

    public void StopOutput()
    {
        CancellationTokenSource? stop;
        Task? loop;
        lock (_gate)
        {
            stop = _stop;
            loop = _loop;
            _stop = null;
            _loop = null;
        }
        stop?.Cancel();
        try { loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* The output loop is stopping. */ }
        stop?.Dispose();
        lock (_gate)
        {
            CloseVideoLocked();
            Sending = false;
            _appliedPattern = "";
            _appliedBrightness = -1;
            if (Source != "Idle")
                Source = "Stopped";
        }
    }

    public void Disconnect()
    {
        StopOutput();
        CloseLink();
        lock (_gate)
        {
            Connected = false;
            Simulating = false;
            Iface = "";
            Cards = [];
            Source = "Idle";
            FramesSent = 0;
            _hardwarePattern = "";
            _appliedPattern = "";
            _appliedBrightness = -1;
        }
    }

    public void Dispose() => Disconnect();

    private void EnsureOutput()
    {
        lock (_gate)
        {
            if (!Connected || _link is null)
                throw new TransportException("Discover a receiving card, or start practice mode, before sending.");
            if (_loop is { IsCompleted: false })
            {
                Sending = true;
                return;
            }

            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            Sending = true;
            LastError = "";
            _loop = Task.Run(() => Run(token), token);
        }
    }

    private void Run(CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        long nextTick = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                Tick();
                lock (_gate)
                {
                    if (LastError == LivePictureMessage)
                    {
                        // Keep the live-picture notice. It is not a send failure.
                    }
                    else if (LastError.Length > 0 && Simulating)
                        LastError = "";
                    else if (LastError.Length > 0 && _mediaKind == "pattern")
                        LastError = "";
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                    LastError = ex.Message;
                token.WaitHandle.WaitOne(50);
                nextTick = clock.ElapsedTicks;
                continue;
            }

            int fps;
            lock (_gate) fps = Fps;
            var interval = Math.Max(1, Stopwatch.Frequency / Math.Max(1, fps));
            nextTick += interval;
            var now = clock.ElapsedTicks;
            if (now > nextTick)
            {
                nextTick = now;
                continue;
            }

            var remainingMs = (nextTick - now) * 1000.0 / Stopwatch.Frequency;
            if (remainingMs >= 1)
                token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(remainingMs));
            while (!token.IsCancellationRequested && clock.ElapsedTicks < nextTick)
                Thread.SpinWait(20);
        }
    }

    private void Tick() => SendCurrent();

    private void StartVideoReaderLocked()
    {
        _videoStop = new CancellationTokenSource();
        var token = _videoStop.Token;
        var decoder = _video ?? throw new InvalidOperationException("Video decoder is missing.");
        _videoReader = Task.Run(() => ReadVideo(decoder, token));
    }

    private void ReadVideo(VideoDecoder decoder, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            byte[]? next;
            try
            {
                next = decoder.Read();
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (!token.IsCancellationRequested && _video == decoder)
                        LastError = ex.Message;
                }
                return;
            }

            lock (_gate)
            {
                if (token.IsCancellationRequested || _video != decoder)
                    return;
                if (next is null)
                {
                    CloseVideoLocked();
                    Source = "Video ended";
                    return;
                }

                _videoFrame = next;
                _frame = PanelMedia.Compose(next, _videoWidth, _videoHeight, Width, Height, _layout, FitMode);
            }
        }
    }

    private void SendCurrent()
    {
        IFrameLink link;
        bool simulating;
        string kind;
        string pattern;
        int brightness;
        lock (_gate)
        {
            if (_link is null)
                throw new TransportException("The Ethernet link is closed.");
            link = _link;
            simulating = Simulating;
            kind = _mediaKind;
            pattern = _hardwarePattern;
            brightness = Brightness;
        }

        var started = Stopwatch.GetTimestamp();
        if (!simulating)
        {
            if (kind is "image" or "video")
            {
                lock (_gate)
                    LastError = LivePictureMessage;
            }
            else if (kind == "pattern")
            {
                ApplyHardwarePattern(link, pattern, brightness);
            }
        }

        var elapsedMs = (int)Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        lock (_gate)
        {
            FramesSent++;
            LastSendMs = elapsedMs;
            _rateWindowFrames++;
            var window = DateTime.UtcNow - _rateWindowStart;
            if (window >= TimeSpan.FromSeconds(1))
            {
                MeasuredFps = (int)Math.Round(_rateWindowFrames / window.TotalSeconds);
                _rateWindowFrames = 0;
                _rateWindowStart = DateTime.UtcNow;
            }
        }
    }

    private void ApplyHardwarePattern(IFrameLink link, string pattern, int brightness)
    {
        lock (_gate)
        {
            if (_appliedPattern == pattern && _appliedBrightness == brightness)
                return;
        }

        WriteRegister(link, Protocol.RegBrightness, [(byte)Math.Clamp(brightness, 0, 255)]);
        if (pattern == "black")
        {
            WriteRegister(link, Protocol.RegSelfTest, [Protocol.SelfTestNormal]);
            WriteRegister(link, Protocol.RegBlackout, [0xFF]);
        }
        else
        {
            var test = Protocol.SelfTestFor(pattern);
            if (test is null)
                return;
            WriteRegister(link, Protocol.RegBlackout, [0x00]);
            WriteRegister(link, Protocol.RegSelfTest, [test.Value]);
        }

        lock (_gate)
        {
            _appliedPattern = pattern;
            _appliedBrightness = brightness;
        }
    }

    private void PushBrightness()
    {
        IFrameLink? link;
        bool simulating;
        int brightness;
        lock (_gate)
        {
            link = _link;
            simulating = Simulating;
            brightness = Brightness;
        }
        if (link is null || simulating)
            return;
        try
        {
            WriteRegister(link, Protocol.RegBrightness, [(byte)brightness]);
            lock (_gate)
                _appliedBrightness = brightness;
        }
        catch (Exception ex)
        {
            lock (_gate)
                LastError = ex.Message;
        }
    }

    private bool ResizeLocked(int width, int height)
    {
        width = Math.Clamp(width, 1, MaxPanelSide);
        height = Math.Clamp(height, 1, MaxPanelSide);
        if (width == Width && height == Height && _frame.Length == width * height * 3)
            return false;

        var oldWidth = Width;
        var oldHeight = Height;
        Width = width;
        Height = height;
        if (_mediaKind is "image" or "video")
            _layout = PanelLayout.ScaleToPanel(_layout, oldWidth, oldHeight, Width, Height);
        else
            _layout = new PanelRect(0, 0, Width, Height);

        if (_mediaKind == "image" && _imagePixels is not null)
            _frame = PanelMedia.Compose(_imagePixels, _sourceWidth, _sourceHeight, Width, Height, _layout, FitMode);
        else if (_mediaKind == "video" && _videoFrame is not null)
            _frame = PanelMedia.Compose(_videoFrame, _videoWidth, _videoHeight, Width, Height, _layout, FitMode);
        else if (_mediaKind == "pattern" && _hardwarePattern.Length > 0)
            _frame = Patterns.Render(_hardwarePattern, Width, Height);
        else
            _frame = new byte[Width * Height * 3];
        return true;
    }

    private void RefitMedia()
    {
        string kind;
        lock (_gate)
            kind = _mediaKind;
        if (kind is "image" or "video")
            ComposeMedia();
        else if (kind == "pattern")
        {
            lock (_gate)
            {
                if (_hardwarePattern.Length > 0)
                    _frame = Patterns.Render(_hardwarePattern, Width, Height);
            }
        }
    }

    private void ComposeMedia()
    {
        lock (_gate)
        {
            if (_mediaKind == "image" && _imagePixels is not null)
                _frame = PanelMedia.Compose(_imagePixels, _sourceWidth, _sourceHeight, Width, Height, _layout, FitMode);
            else if (_mediaKind == "video" && _videoFrame is not null)
                _frame = PanelMedia.Compose(_videoFrame, _videoWidth, _videoHeight, Width, Height, _layout, FitMode);
        }
    }

    private void ClearMediaLocked()
    {
        _imagePixels = null;
        _videoFrame = null;
        _sourceWidth = 0;
        _sourceHeight = 0;
        _videoWidth = 0;
        _videoHeight = 0;
    }

    private static string NormalizeFit(string mode) => mode switch
    {
        "cover" => "cover",
        "stretch" => "stretch",
        _ => "contain"
    };

    private void CloseVideoLocked()
    {
        _videoStop?.Cancel();
        _videoStop = null;
        _videoReader = null;
        _video?.Dispose();
        _video = null;
        _videoFrame = null;
    }

    private void CloseLink()
    {
        _link?.Dispose();
        _link = null;
    }

    // A laptop cabled straight to one card is addressed the way NovaLCT's
    // virtual controller addresses it: sender 0, port 0, card 0.
    // Broadcast reads are only a fallback, and only after that card index.
    internal static readonly (byte Destination, byte Port)[] ProbeTargets =
    [
        (0x00, 0x00),
        (0xFF, 0x00),
        (0x00, 0xFF),
        (0xFF, 0xFF),
    ];

    internal IReadOnlyList<ReceiverInfo> ProbeForTest(IFrameLink link) => Probe(link);

    private List<ReceiverInfo> Probe(IFrameLink link)
    {
        LastProbePackets = 0;
        LastRawPackets = 0;
        var cards = new List<ReceiverInfo>();

        foreach (var (destination, port) in ProbeTargets)
        {
            var direct = destination == 0x00 && port == 0x00;
            var first = ReadCard(link, destination, port, 0, attempts: direct ? 2 : 1, timeoutMs: direct ? 700 : 400);
            if (first is null)
            {
                var broadcast = Read(link, destination, port, 0xFFFF, Protocol.RegModel, 2, attempts: 1, timeoutMs: 400);
                if (broadcast is null || broadcast.Length < 2)
                    continue;

                first = ReadCard(link, destination, port, 0, attempts: 1, timeoutMs: 400)
                    ?? CardFromModel(0, broadcast, 0, 0);
            }

            _dest = destination;
            _port = port;
            cards.Add(first);
            for (ushort index = 1; index < 8; index++)
            {
                var next = ReadCard(link, destination, port, index, attempts: 1, timeoutMs: 300);
                if (next is null)
                    break;
                cards.Add(next);
            }

            _writeCard = cards.Count == 1 ? (ushort)cards[0].Index : (ushort)0xFFFF;
            return cards;
        }

        return cards;
    }

    private ReceiverInfo? ReadCard(IFrameLink link, byte destination, byte port, ushort index, int attempts, int timeoutMs)
    {
        var model = Read(link, destination, port, index, Protocol.RegModel, 2, attempts, timeoutMs);
        if (model is null || model.Length < 2)
            return null;

        var firmware = Read(link, destination, port, index, Protocol.RegFirmware, 4, attempts: 1, timeoutMs: 300) ?? [];
        var widthBytes = Read(link, destination, port, index, Protocol.RegWidth, 2, attempts: 1, timeoutMs: 300);
        var heightBytes = Read(link, destination, port, index, Protocol.RegHeight, 2, attempts: 1, timeoutMs: 300);
        var width = widthBytes is { Length: >= 2 } ? widthBytes[0] | (widthBytes[1] << 8) : 0;
        var height = heightBytes is { Length: >= 2 } ? heightBytes[0] | (heightBytes[1] << 8) : 0;
        return CardFromModel(index, model, width, height, firmware);
    }

    private static ReceiverInfo CardFromModel(int index, byte[] model, int width, int height, byte[]? firmware = null)
    {
        var modelId = model.Length >= 2 ? model[0] | (model[1] << 8) : 0;
        var version = firmware is { Length: > 0 } ? Convert.ToHexString(firmware) : "unknown";
        return new ReceiverInfo(index, modelId, version, width, height);
    }

    private byte[]? Read(IFrameLink link, byte destination, byte port, ushort card, uint address, ushort length, int attempts, int timeoutMs = 350)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            Drain(link);
            var serial = NextSerial();
            var mars = Protocol.ReadRequest(serial, destination, port, card, address, length);
            link.Send(Protocol.EthernetFrame(link.SourceMac, mars));
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                var packet = link.Receive(deadline - DateTime.UtcNow);
                if (packet is null)
                    continue;
                if (IsOwnFrame(packet, link.SourceMac))
                    continue;
                LastRawPackets++;
                var reply = Protocol.ParseEthernet(packet);
                if (reply is null)
                    continue;
                LastProbePackets++;
                if (reply.Serial != serial || reply.Ack != Protocol.AckOk || reply.Address != address)
                    continue;
                if (reply.Data.Length >= length)
                    return reply.Data;
            }
        }
        return null;
    }

    private static void Drain(IFrameLink link)
    {
        var until = DateTime.UtcNow.AddMilliseconds(15);
        while (DateTime.UtcNow < until)
        {
            if (link.Receive(TimeSpan.FromMilliseconds(1)) is null)
                return;
        }
    }

    private static bool IsOwnFrame(byte[] packet, byte[] sourceMac)
    {
        if (packet.Length < 12 || sourceMac.Length != 6)
            return false;
        for (var i = 0; i < 6; i++)
        {
            if (packet[6 + i] != sourceMac[i])
                return false;
        }
        return true;
    }

    private void WriteRegister(IFrameLink link, uint address, byte[] data)
    {
        var mars = Protocol.WriteRequest(NextSerial(), _dest, _port, _writeCard, address, data);
        link.Send(Protocol.EthernetFrame(link.SourceMac, mars));
    }

    private byte NextSerial()
    {
        lock (_gate)
        {
            var serial = _serial;
            _serial++;
            return serial;
        }
    }
}
