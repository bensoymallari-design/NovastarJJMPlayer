using System.Diagnostics;
using NovastarJJMPlayer.Core;
using Xunit;

namespace NovastarJJMPlayer.Tests;

public class ProtocolTests
{
    [Theory]
    [InlineData("Ethernet 10-QoS Packet Scheduler-0000")]
    [InlineData("Ethernet 10-WFP Native MAC Layer LightWeight Filter-0000")]
    [InlineData("Local Area Connection* 9")]
    [InlineData("Bluetooth Network Connection")]
    public void HidesWindowsFilterAdapters(string name)
    {
        Assert.True(FrameTransport.IsIgnoredAdapter(name));
    }

    [Theory]
    [InlineData("Ethernet 10")]
    [InlineData("Ethernet")]
    public void KeepsRealEthernetAdapters(string name)
    {
        Assert.False(FrameTransport.IsIgnoredAdapter(name));
    }

    [Fact]
    public void UnknownAdapterSpeedIsIgnored()
    {
        Assert.False(FrameTransport.KnownSpeed(-1));
        Assert.False(FrameTransport.KnownSpeed(4_294_967_295_000_000));
        Assert.True(FrameTransport.KnownSpeed(1_000_000_000));
    }

    [Fact]
    public void NoCardMessageNamesASlowLink()
    {
        var message = FrameTransport.NoCardMessage(0, 0, new LinkStatus(true, true, 100_000_000, "Ethernet 2"));
        Assert.Contains("100 Mb/s", message);
        Assert.Contains("1.0 Gbps", message);
    }

    [Fact]
    public void NoCardMessageNamesMissingNosendingModeOnAGigabitLink()
    {
        var message = FrameTransport.NoCardMessage(0, 0, new LinkStatus(true, true, 1_000_000_000, "Ethernet"));
        Assert.Contains("1000 Mb/s", message);
        Assert.Contains("MRV416", message);
        Assert.Contains("Nosending Mode", message);
        Assert.Contains("sending card", message);
    }

    [Fact]
    public void NoCardMessageNamesADownAdapter()
    {
        var message = FrameTransport.NoCardMessage(0, 0, new LinkStatus(true, false, 0, "Ethernet 2"));
        Assert.Contains("down", message);
        Assert.Contains("MRV416", message);
    }

    [Fact]
    public void BrightnessWriteMatchesThePublishedMarsPacket()
    {
        var packet = Protocol.WriteRequest(0, 0xFF, 0xFF, 0xFFFF, Protocol.RegBrightness, [0x00]);
        Assert.Equal(Convert.FromHexString("55AA0000FEFF01FFFFFF010001000002010000555A"), packet);
    }

    [Fact]
    public void EthernetFrameCarriesTheMarsPayload()
    {
        var mars = Protocol.ReadRequest(4, 0xFF, 0x00, 0, Protocol.RegWidth, 2);
        var frame = Protocol.EthernetFrame([0x02, 0x11, 0x22, 0x33, 0x44, 0x55], mars);
        Assert.True(frame.Length >= 60);
        Assert.Equal(Protocol.BroadcastMac, frame[..6]);
        Assert.Equal(new byte[] { 0x02, 0x11, 0x22, 0x33, 0x44, 0x55 }, frame[6..12]);
        Assert.Equal(0x09, frame[12]);
        Assert.Equal(0x5A, frame[13]);
        Assert.Equal(mars, frame[14..(14 + mars.Length)]);
    }

    [Fact]
    public void ParseReplyReadsWidth()
    {
        var reply = new byte[18 + 2 + 2];
        reply[0] = 0xAA;
        reply[1] = 0x55;
        reply[2] = 0x00;
        reply[3] = 4;
        reply[4] = 0x00;
        reply[5] = 0xFE;
        reply[6] = 0x01;
        reply[7] = 0x00;
        reply[8] = 0x00;
        reply[9] = 0x00;
        reply[10] = Protocol.Read;
        reply[12] = 0x17;
        reply[13] = 0x00;
        reply[14] = 0x00;
        reply[15] = 0x02;
        reply[16] = 0x02;
        reply[17] = 0x00;
        reply[18] = 0x00;
        reply[19] = 0x01;
        var checksum = Protocol.Checksum(reply.AsSpan(2, 18));
        reply[20] = (byte)(checksum & 0xFF);
        reply[21] = (byte)(checksum >> 8);

        var frame = Protocol.EthernetFrame([0x02, 0, 0, 0, 0, 1], reply);
        var parsed = Protocol.ParseEthernet(frame);
        Assert.NotNull(parsed);
        Assert.Equal(Protocol.RegWidth, parsed.Address);
        Assert.Equal(256, parsed.Data[0] | (parsed.Data[1] << 8));
    }

    [Fact]
    public void SelfTestCodesMatchTheCardPatterns()
    {
        Assert.Equal(Protocol.SelfTestRed, Protocol.SelfTestFor("red"));
        Assert.Equal(Protocol.SelfTestGreen, Protocol.SelfTestFor("green"));
        Assert.Equal(Protocol.SelfTestBlue, Protocol.SelfTestFor("blue"));
        Assert.Null(Protocol.SelfTestFor("black"));
    }

    [Fact]
    public void LandscapeImageCoversATallPanel()
    {
        var source = new byte[640 * 360 * 3];
        for (var i = 0; i < source.Length; i += 3)
        {
            source[i] = 200;
            source[i + 1] = 40;
            source[i + 2] = 10;
        }

        var contain = PanelMedia.Fit(source, 640, 360, 192, 384, "contain");
        Assert.Equal(192 * 384 * 3, contain.Length);
        Assert.Equal(0, contain[0]);
        var middle = ((192 * 192) + 96) * 3;
        Assert.Equal(200, contain[middle]);

        var cover = PanelMedia.Fit(source, 640, 360, 192, 384, "cover");
        Assert.Equal(200, cover[0]);
        Assert.Equal(200, cover[cover.Length - 3]);
    }

    [Fact]
    public void ContainPresetCentersAWidePictureOnATallPanel()
    {
        var layout = PanelLayout.Preset("contain", 640, 360, 192, 384);
        Assert.Equal(192, layout.Width);
        Assert.Equal(108, layout.Height);
        Assert.Equal(0, layout.X);
        Assert.Equal(138, layout.Y);
    }

    [Fact]
    public void MoveSnapsToThePanelEdgeAndCenter()
    {
        var nearLeft = PanelLayout.SnapMove(new PanelRect(3, 20, 40, 20), 128, 64, 4);
        Assert.Equal(0, nearLeft.Rect.X);
        Assert.Contains(nearLeft.Guides, guide => guide.Vertical && guide.Position == 0);

        var nearCenter = PanelLayout.SnapMove(new PanelRect(42, 22, 40, 20), 128, 64, 4);
        Assert.Equal(44, nearCenter.Rect.X);
        Assert.Contains(nearCenter.Guides, guide => guide.Vertical && guide.Position == 64);
    }

    [Fact]
    public void ComposePlacesThePictureInsideTheLayoutBox()
    {
        var source = new byte[8 * 8 * 3];
        for (var i = 0; i < source.Length; i += 3)
        {
            source[i] = 20;
            source[i + 1] = 180;
            source[i + 2] = 40;
        }

        var frame = PanelMedia.Compose(source, 8, 8, 32, 16, new PanelRect(4, 2, 8, 6), "stretch");
        Assert.Equal(0, frame[0]);
        var inside = ((2 * 32) + 4) * 3;
        Assert.Equal(20, frame[inside]);
        Assert.Equal(180, frame[inside + 1]);
        var outside = ((2 * 32) + 12) * 3;
        Assert.Equal(0, frame[outside]);
    }

    [Fact]
    public void MovingAnImageUpdatesThePanelFrame()
    {
        var path = Path.Combine(Path.GetTempPath(), $"panel-layout-{Guid.NewGuid():N}.bmp");
        WriteSolidBmp(path, 16, 16, 30, 160, 220);
        try
        {
            using var engine = new PlayerEngine();
            engine.Discover("", simulate: true);
            engine.ShowImage(path, "stretch");
            engine.SetMediaLayout(new PanelRect(8, 4, 20, 12));
            var frame = engine.CopyFrame();
            Assert.Equal(new PanelRect(8, 4, 20, 12), engine.MediaLayout);
            Assert.Equal(0, frame[0]);
            var inside = ((4 * engine.Width) + 8) * 3;
            Assert.Equal(30, frame[inside]);
            Assert.Equal(160, frame[inside + 1]);
            Assert.Equal(220, frame[inside + 2]);
            engine.StopOutput();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ResizeKeepsTheImageOnThePanel()
    {
        var path = Path.Combine(Path.GetTempPath(), $"panel-resize-{Guid.NewGuid():N}.bmp");
        WriteSolidBmp(path, 16, 16, 30, 160, 220);
        try
        {
            using var engine = new PlayerEngine();
            engine.Discover("", simulate: true);
            engine.ShowImage(path, "stretch");
            engine.Configure(width: 64, height: 32);
            var frame = engine.CopyFrame();
            Assert.Equal(64 * 32 * 3, frame.Length);
            Assert.Equal(30, frame[0]);
            Assert.Equal(160, frame[1]);
            Assert.Equal(220, frame[2]);
            engine.StopOutput();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoopingVideoKeepsSendingLitFrames()
    {
        if (!PanelMedia.FfmpegAvailable())
            return;

        var path = Path.Combine(Path.GetTempPath(), $"panel-video-{Guid.NewGuid():N}.mp4");
        using (var ffmpeg = Process.Start(new ProcessStartInfo
        {
            FileName = "ffmpeg",
            Arguments = $"-y -f lavfi -i color=c=0x1E78D2:s=64x32:rate=10 -t 1 -pix_fmt yuv420p \"{path}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        }))
        {
            ffmpeg!.WaitForExit(10000);
            Assert.Equal(0, ffmpeg.ExitCode);
        }

        try
        {
            using var engine = new PlayerEngine();
            engine.Discover("", simulate: true);
            engine.Configure(fps: 20);
            engine.ShowPattern("red");
            engine.ShowVideo(path, loop: true, mode: "stretch");
            Thread.Sleep(700);
            Assert.Equal("Video", engine.Source);
            Assert.True(engine.FramesSent > 5);
            var frame = engine.CopyFrame();
            Assert.Contains(frame, value => value != 0);
            engine.StopOutput();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SameSizeConfigureKeepsTheCurrentPicture()
    {
        using var engine = new PlayerEngine();
        engine.Discover("", simulate: true);
        engine.ShowPattern("red");
        var before = engine.CopyFrame();
        engine.Configure(width: engine.Width, height: engine.Height, brightness: 90);
        Assert.Equal(before, engine.CopyFrame());
        engine.StopOutput();
    }

    [Fact]
    public void DiscoverFindsACardThatAnswersOnlyAsCardZero()
    {
        var link = new CardZeroLink();
        using var engine = new PlayerEngine();
        var cards = engine.ProbeForTest(link);
        Assert.Single(cards);
        Assert.Equal(0x4160, cards[0].Model);
        Assert.Equal(256, cards[0].Width);
        Assert.Equal(128, cards[0].Height);
        Assert.Contains(link.Asked, item => item.Destination == 0x00 && item.Port == 0x00 && item.Card == 0);
        Assert.DoesNotContain(link.Asked, item => item.Card == 0xFFFF);
    }

    [Fact]
    public void PracticeDiscoverUsesThePracticePanelSize()
    {
        using var engine = new PlayerEngine();
        var cards = engine.Discover("", simulate: true);
        Assert.Single(cards);
        Assert.Equal(256, engine.Width);
        Assert.Equal(128, engine.Height);
        Assert.True(engine.Simulating);
    }

    private static void WriteSolidBmp(string path, int width, int height, byte r, byte g, byte b)
    {
        var stride = (width * 3 + 3) & ~3;
        var pixels = stride * height;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(54 + pixels);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write((short)24);
        writer.Write(0);
        writer.Write(pixels);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        var row = new byte[stride];
        for (var x = 0; x < width; x++)
        {
            row[x * 3] = b;
            row[x * 3 + 1] = g;
            row[x * 3 + 2] = r;
        }
        for (var y = 0; y < height; y++)
            writer.Write(row);
    }
}

file sealed class CardZeroLink : IFrameLink
{
    private readonly Queue<byte[]> _replies = new();

    public byte[] SourceMac { get; } = [0x02, 0x00, 0x00, 0x00, 0x00, 0x01];
    public List<(byte Destination, byte Port, ushort Card)> Asked { get; } = [];

    public void Send(byte[] frame)
    {
        if (frame.Length < 14 + Protocol.MarsHeaderSize)
            return;
        var mars = frame.AsSpan(14);
        if (mars[0] != 0x55 || mars[1] != 0xAA || mars[10] != Protocol.Read)
            return;

        var destination = mars[5];
        var port = mars[7];
        var card = (ushort)(mars[8] | (mars[9] << 8));
        Asked.Add((destination, port, card));
        if (destination != 0x00 || port != 0x00 || card != 0)
            return;

        var address = (uint)(mars[12] | (mars[13] << 8) | (mars[14] << 16) | (mars[15] << 24));
        var length = (ushort)(mars[16] | (mars[17] << 8));
        var data = address switch
        {
            Protocol.RegModel => new byte[] { 0x60, 0x41 },
            Protocol.RegFirmware => new byte[] { 0x01, 0x02, 0x03, 0x04 },
            Protocol.RegWidth => new byte[] { 0x00, 0x01 },
            Protocol.RegHeight => new byte[] { 0x80, 0x00 },
            _ => new byte[length]
        };
        if (data.Length < length)
            data = new byte[length];

        var reply = new byte[Protocol.MarsHeaderSize + data.Length + 2];
        reply[0] = 0xAA;
        reply[1] = 0x55;
        reply[3] = mars[3];
        reply[4] = destination;
        reply[5] = Protocol.Computer;
        reply[6] = Protocol.DeviceReceivingCard;
        reply[7] = port;
        reply[8] = (byte)(card & 0xFF);
        reply[9] = (byte)(card >> 8);
        reply[10] = Protocol.Read;
        reply[12] = mars[12];
        reply[13] = mars[13];
        reply[14] = mars[14];
        reply[15] = mars[15];
        reply[16] = (byte)(data.Length & 0xFF);
        reply[17] = (byte)(data.Length >> 8);
        data.CopyTo(reply, Protocol.MarsHeaderSize);
        var checksum = Protocol.Checksum(reply.AsSpan(2, Protocol.MarsHeaderSize - 2 + data.Length));
        reply[^2] = (byte)(checksum & 0xFF);
        reply[^1] = (byte)(checksum >> 8);

        var answer = Protocol.EthernetFrame([0x54, 0xB5, 0x6C, 0x00, 0x00, 0x01], reply);
        _replies.Enqueue(answer);
    }

    public byte[]? Receive(TimeSpan timeout) => _replies.Count == 0 ? null : _replies.Dequeue();

    public void Dispose() { }
}
