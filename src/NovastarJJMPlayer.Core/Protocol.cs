namespace NovastarJJMPlayer.Core;

public sealed record ReceiverInfo(
    int Index,
    int Model,
    string Firmware,
    int Width,
    int Height)
{
    public string Label =>
        $"Card {Index} · model 0x{Model:X4} · firmware {Firmware} · {Width}×{Height}";
}

public sealed record MarsReply(byte Serial, byte Ack, byte DeviceType, ushort CardIndex, uint Address, byte[] Data);

/// <summary>
/// NovaStar Mars register frames. These read and write a receiving card.
/// They are not the live picture stream a sending card puts on the cable.
/// </summary>
public static class Protocol
{
    public static readonly byte[] BroadcastMac = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
    public static readonly string[] ColorOrders = ["RGB", "BGR", "GRB", "RBG", "GBR", "BRG"];

    // Public Layer-2 notes wrap the Mars payload in EtherType 0x095A.
    // Replies are accepted by the Mars header as well, because that wrapper
    // has not been confirmed on an MRV416.
    public const byte EtherTypeHi = 0x09;
    public const byte EtherTypeLo = 0x5A;
    public const int MinFrameSize = 60;
    public const int MarsHeaderSize = 18;

    public const byte Computer = 0xFE;
    public const byte DeviceReceivingCard = 0x01;
    public const byte Read = 0x00;
    public const byte Write = 0x01;
    public const byte AckOk = 0x00;

    public const uint RegModel = 0x00000000;
    public const uint RegFirmware = 0x00000002;
    public const uint RegBrightness = 0x02000001;
    public const uint RegWidth = 0x02000017;
    public const uint RegHeight = 0x02000019;
    public const uint RegBlackout = 0x02000100;
    public const uint RegSelfTest = 0x02000101;

    public const byte SelfTestNormal = 0x00;
    public const byte SelfTestRed = 0x02;
    public const byte SelfTestGreen = 0x03;
    public const byte SelfTestBlue = 0x04;
    public const byte SelfTestWhite = 0x05;
    public const byte SelfTestHorizontalLines = 0x06;
    public const byte SelfTestVerticalLines = 0x07;
    public const byte SelfTestDiagonalLines = 0x08;
    public const byte SelfTestGrayRamp = 0x09;

    public static byte[] ReadRequest(byte serial, byte destination, byte port, ushort cardIndex, uint address, ushort length) =>
        Build(serial, destination, port, cardIndex, Read, address, length, []);

    public static byte[] WriteRequest(byte serial, byte destination, byte port, ushort cardIndex, uint address, ReadOnlySpan<byte> data) =>
        Build(serial, destination, port, cardIndex, Write, address, (ushort)data.Length, data);

    public static byte[] EthernetFrame(ReadOnlySpan<byte> sourceMac, ReadOnlySpan<byte> mars)
    {
        if (sourceMac.Length != 6)
            throw new ArgumentException("Source MAC must be 6 bytes.");

        var frame = new byte[Math.Max(MinFrameSize, 14 + mars.Length)];
        BroadcastMac.CopyTo(frame, 0);
        sourceMac.CopyTo(frame.AsSpan(6));
        frame[12] = EtherTypeHi;
        frame[13] = EtherTypeLo;
        mars.CopyTo(frame.AsSpan(14));
        return frame;
    }

    public static MarsReply? ParseEthernet(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 14 + MarsHeaderSize + 2)
            return null;

        // Prefer the documented wrapper, then scan for a reply header in case
        // the card answers with a different EtherType.
        if (frame[12] == EtherTypeHi && frame[13] == EtherTypeLo)
        {
            var wrapped = ParseMars(frame[14..]);
            if (wrapped is not null)
                return wrapped;
        }

        for (var offset = 12; offset <= frame.Length - (MarsHeaderSize + 2); offset++)
        {
            if (frame[offset] == 0xAA && frame[offset + 1] == 0x55)
            {
                var parsed = ParseMars(frame[offset..]);
                if (parsed is not null)
                    return parsed;
            }
        }

        return null;
    }

    public static MarsReply? ParseMars(ReadOnlySpan<byte> mars)
    {
        if (mars.Length < MarsHeaderSize + 2)
            return null;
        if (mars[0] != 0xAA || mars[1] != 0x55)
            return null;

        var length = mars[16] | (mars[17] << 8);
        var total = MarsHeaderSize + length + 2;
        if (mars.Length < total)
            return null;

        var expected = Checksum(mars.Slice(2, MarsHeaderSize - 2 + length));
        var actual = (ushort)(mars[total - 2] | (mars[total - 1] << 8));
        if (expected != actual)
            return null;

        var data = mars.Slice(MarsHeaderSize, length).ToArray();
        var card = (ushort)(mars[8] | (mars[9] << 8));
        var address = (uint)(mars[12] | (mars[13] << 8) | (mars[14] << 16) | (mars[15] << 24));
        return new MarsReply(mars[3], mars[2], mars[6], card, address, data);
    }

    public static ushort Checksum(ReadOnlySpan<byte> body)
    {
        var sum = 0x5555;
        foreach (var value in body)
            sum += value;
        return (ushort)(sum & 0xFFFF);
    }

    public static byte? SelfTestFor(string pattern) => pattern switch
    {
        "red" => SelfTestRed,
        "green" => SelfTestGreen,
        "blue" => SelfTestBlue,
        "white" => SelfTestWhite,
        "bars" => SelfTestHorizontalLines,
        "grid" => SelfTestVerticalLines,
        "gradient" => SelfTestGrayRamp,
        "checker" => SelfTestDiagonalLines,
        _ => null
    };

    public static byte[] ReorderRow(ReadOnlySpan<byte> pixels, string colorOrder)
    {
        var order = colorOrder.ToUpperInvariant();
        if (Array.IndexOf(ColorOrders, order) < 0)
            throw new ArgumentException($"Unsupported color order: {colorOrder}");
        if (order == "RGB")
            return pixels.ToArray();

        var map = order.Select(ch => ch switch { 'R' => 0, 'G' => 1, 'B' => 2, _ => 0 }).ToArray();
        var output = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i += 3)
        {
            output[i] = pixels[i + map[0]];
            output[i + 1] = pixels[i + map[1]];
            output[i + 2] = pixels[i + map[2]];
        }

        return output;
    }

    private static byte[] Build(byte serial, byte destination, byte port, ushort cardIndex, byte direction, uint address, ushort length, ReadOnlySpan<byte> data)
    {
        var mars = new byte[MarsHeaderSize + data.Length + 2];
        mars[0] = 0x55;
        mars[1] = 0xAA;
        mars[2] = 0x00;
        mars[3] = serial;
        mars[4] = Computer;
        mars[5] = destination;
        mars[6] = DeviceReceivingCard;
        mars[7] = port;
        mars[8] = (byte)(cardIndex & 0xFF);
        mars[9] = (byte)(cardIndex >> 8);
        mars[10] = direction;
        mars[11] = 0x00;
        mars[12] = (byte)(address & 0xFF);
        mars[13] = (byte)((address >> 8) & 0xFF);
        mars[14] = (byte)((address >> 16) & 0xFF);
        mars[15] = (byte)((address >> 24) & 0xFF);
        mars[16] = (byte)(length & 0xFF);
        mars[17] = (byte)(length >> 8);
        data.CopyTo(mars.AsSpan(MarsHeaderSize));
        var checksum = Checksum(mars.AsSpan(2, MarsHeaderSize - 2 + data.Length));
        mars[^2] = (byte)(checksum & 0xFF);
        mars[^1] = (byte)(checksum >> 8);
        return mars;
    }
}
