# NovastarJJMPlayer

.NET desktop player for a NovaStar MRV416 receiving card. It talks to the card from this computer over Ethernet, without a sending card in the cable.

The published Windows app is self-contained. The laptop does not need Python or a separate .NET install.

## Is this the same as ColorlightJJMPlayer?

The window, preview, image placement, and practice mode follow ColorlightJJMPlayer. The wire format does not.

A Colorlight 5A-75E accepts picture rows from a PC. An MRV416 accepts configuration commands on the same kind of cable, and it lights the modules from the picture stream a NovaStar sending card produces. That picture stream is not the Colorlight format, and it is not published. Sending Colorlight frames to an MRV416 does not light the panel.

What this player can do on a direct cable:

- Find the card and read the width and height stored on it.
- Set brightness.
- Ask the card to show its own red, green, blue, white, line, and gray patterns.
- Blank the panel.

What it cannot do:

- Send an opened image or video to the MRV416. Those stay in the preview. The card keeps waiting for a sending-card picture, and its green light flashes three times every half second while the cable is linked and no picture is arriving.

NovaStar documents a "no sending card" mode for some older receiving cards, such as the MRV300 and MRV336, used with NovaLCT. The MRV416 specification describes the Ethernet ports as the link to a sending card and to the next receiving card. It does not list no-sending-card mode. Discover is still worth trying: a card that answers can run the built-in patterns. A card that stays silent needs its NovaStar sender for a live picture.

## What you need

- A **gigabit** Ethernet port, either built into the laptop or on a USB gigabit adapter. The MRV416 link is 1 Gb/s.
- A Cat5e or Cat6 cable from that adapter to either Ethernet socket on the receiving card. Do not use Wi-Fi.
- The receiving card powered, with its HUB75E cables on the LED modules.
- Module settings already saved on the card with NovaLCT. The saved receiving-card file is usually `.rcfgx`. A Colorlight `.rcvbp` file does not configure an MRV416.
- [Npcap](https://npcap.com), with WinPcap compatibility enabled. Windows does not let an ordinary program send these Ethernet frames without that driver.
- Start the app as Administrator.

Video preview also needs `ffmpeg` on the PATH. Images and test patterns do not.

## Run the Windows app

If you have the published folder, open `NovastarJJMPlayer.exe`.

To build it yourself on a computer with the .NET 10 SDK:

```bash
dotnet publish src/NovastarJJMPlayer/NovastarJJMPlayer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```

1. Choose the adapter that is cabled to the card. If the cable is in a USB adapter, choose that USB adapter. The entry should say **up** and **1000 Mb/s**. Do not choose an entry whose name contains QoS, WFP, Filter, or Local Area Connection*.
2. Press **Discover card**. The player asks the first card as sender 0, port 0, card 0, which is the address a laptop uses when it is cabled straight to the card. It fills in the width and height reported by the card when those values are between 1 and 512. An MRV416 loads up to 512×384 with PWM driver chips, or 384×384 with common driver chips. If the window says no card answered, read the red message under the preview: it names the adapter, the link speed, and whether any packet came back.
3. Change the width and height only if the card reports the wrong size. This player does not rotate the picture. A rotated layout belongs in the file saved on the card.
4. Press Red, Green, or Blue. On a card that answered Discover, the player asks the card to show that built-in pattern and also draws it in the preview. Bars, Grid, Fade, and Checker use the card's line and gray patterns, so the panel will not match the preview pixel for pixel.
5. Brightness is written to the card.
6. Open an image or a video to place it in the preview. **Fill and crop** is the default. **Fit inside the panel** keeps the whole picture and leaves black bars. The preview can be dragged and resized. The MRV416 does not receive that picture from this player.
7. Drag the preview's side edges to give the panel preview more room.

**Practice without a card** runs the same controls against a pretend 256×128 panel, including image and video preview.

Keep this traffic on the cable between the laptop and the card.

## MRV416 lights

- Green flashing once a second: the cable is linked and a picture is arriving.
- Green flashing once every 3 seconds: the cable link is down.
- Green flashing three times every half second: the cable is linked, and no picture is arriving.
- Red steady: the card has power.

The card can also show a pattern with no cable: disconnect Ethernet, press the self-test button twice, then press it again to change the pattern.

## Tests

```bash
dotnet test NovastarJJMPlayer.slnx
```
