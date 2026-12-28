using VisorTray.Core.Hud;
using Xunit;

namespace VisorTray.Tests;

public sealed class DeviceConnectionClassifierTests
{
    [Theory]
    [InlineData("Headphones (Sony WH-1000XM5 Stereo)", true, null, ConnectedDeviceCategory.Headphones, "🎧", "Sony WH-1000XM5")]
    [InlineData("Headset (AirPods Pro Hands-Free AG Audio)", true, null, ConnectedDeviceCategory.Headphones, "🎧", "AirPods Pro")]
    [InlineData("Microphone (HyperX QuadCast S)", true, ConnectedDeviceCategory.Microphone, ConnectedDeviceCategory.Microphone, "🎙", "HyperX QuadCast S")]
    [InlineData("Speakers (Realtek High Definition Audio)", true, null, ConnectedDeviceCategory.Speakers, "🔊", "Realtek High Definition")]
    [InlineData("Keychron K2 Mechanical Keyboard", false, ConnectedDeviceCategory.Keyboard, ConnectedDeviceCategory.Keyboard, "⌨", "Keychron K2 Mechanical Keyboard")]
    [InlineData("Logitech MX Master 3S Mouse", false, ConnectedDeviceCategory.Mouse, ConnectedDeviceCategory.Mouse, "🖱", "Logitech MX Master 3S Mouse")]
    [InlineData("Logitech BRIO 4K Webcam", false, ConnectedDeviceCategory.Camera, ConnectedDeviceCategory.Camera, "📷", "Logitech BRIO 4K Webcam")]
    [InlineData("Xbox Wireless Controller", false, null, ConnectedDeviceCategory.Controller, "🎮", "Xbox Wireless Controller")]
    [InlineData("SanDisk Extreme SSD", false, ConnectedDeviceCategory.UsbDevice, ConnectedDeviceCategory.UsbDevice, "🔌", "SanDisk Extreme SSD")]
    public void Classify_MapsIconsAndCleansDeviceNames(
        string rawName,
        bool isAudio,
        ConnectedDeviceCategory? hint,
        ConnectedDeviceCategory expectedCategory,
        string expectedGlyph,
        string expectedCleanName)
    {
        DeviceConnectedNotification? result = DeviceConnectionClassifier.Classify(rawName, hint, isAudio);

        Assert.NotNull(result);
        Assert.Equal(expectedCategory, result!.Category);
        Assert.Equal(expectedGlyph, result.Glyph);
        Assert.Equal(expectedCleanName, result.DeviceName);
        Assert.Equal($"{expectedCleanName} connected", result.DisplayMessage);
    }

    [Theory]
    [InlineData("USB Composite Device")]
    [InlineData("HID-compliant vendor-defined device")]
    [InlineData("USB Input Device")]
    [InlineData("Generic USB Hub")]
    public void Classify_FiltersNoisyGenericUsbInterfaces(string rawName)
    {
        Assert.Null(DeviceConnectionClassifier.Classify(rawName, ConnectedDeviceCategory.UsbDevice, isAudioEndpoint: false));
    }

    [Fact]
    public void Coalescer_PrefersRichestHeadphoneEndpointOverGenericUsbAndSuppressesDuplicates()
    {
        var coalescer = new DeviceArrivalCoalescer(TimeSpan.FromSeconds(5));
        var t0 = new DateTimeOffset(2026, 12, 28, 17, 0, 0, TimeSpan.Zero);

        var usb = DeviceConnectionClassifier.Classify("Jabra Link 380", ConnectedDeviceCategory.UsbDevice, isAudioEndpoint: false)!;
        var mic = DeviceConnectionClassifier.Classify("Headset Microphone (Jabra Evolve2)", ConnectedDeviceCategory.Microphone, isAudioEndpoint: true)!;
        var headphones = DeviceConnectionClassifier.Classify("Headphones (Jabra Evolve2 Stereo)", null, isAudioEndpoint: true)!;

        Assert.True(coalescer.Offer(usb, t0));
        Assert.True(coalescer.Offer(mic, t0.AddMilliseconds(100)));
        Assert.True(coalescer.Offer(headphones, t0.AddMilliseconds(200)));

        DeviceConnectedNotification? best = coalescer.FlushBest(t0.AddMilliseconds(450));
        Assert.NotNull(best);
        Assert.Equal(ConnectedDeviceCategory.Headphones, best!.Category);
        Assert.Equal("🎧", best.Glyph);
        Assert.Equal("Jabra Evolve2 connected", best.DisplayMessage);

        // Duplicate arrival for the same cleaned name within cooldown is suppressed
        Assert.False(coalescer.Offer(headphones, t0.AddSeconds(2)));
        Assert.Null(coalescer.FlushBest(t0.AddSeconds(2)));

        // Reconnect after cooldown is accepted
        Assert.True(coalescer.Offer(headphones, t0.AddSeconds(7)));
    }

    [Fact]
    public void Classify_AndCoalescer_SupportDisconnectedEventsImmediatelyAfterConnect()
    {
        var coalescer = new DeviceArrivalCoalescer(TimeSpan.FromSeconds(5));
        var t0 = new DateTimeOffset(2026, 12, 28, 17, 0, 0, TimeSpan.Zero);

        var connected = DeviceConnectionClassifier.Classify("Headphones (Sony WH-1000XM5 Stereo)", null, isAudioEndpoint: true, isConnected: true)!;
        var disconnected = DeviceConnectionClassifier.Classify("Headphones (Sony WH-1000XM5 Stereo)", null, isAudioEndpoint: true, isConnected: false)!;

        Assert.Equal("Sony WH-1000XM5 connected", connected.DisplayMessage);
        Assert.Equal("Sony WH-1000XM5 disconnected", disconnected.DisplayMessage);

        Assert.True(coalescer.Offer(connected, t0));
        Assert.NotNull(coalescer.FlushBest(t0.AddMilliseconds(450)));

        // Disconnecting 1 second later is NOT blocked by the connect cooldown
        Assert.True(coalescer.Offer(disconnected, t0.AddSeconds(1)));
        DeviceConnectedNotification? outBest = coalescer.FlushBest(t0.AddSeconds(1.5));
        Assert.NotNull(outBest);
        Assert.False(outBest!.IsConnected);
        Assert.Equal("Sony WH-1000XM5 disconnected", outBest.DisplayMessage);
    }
}
