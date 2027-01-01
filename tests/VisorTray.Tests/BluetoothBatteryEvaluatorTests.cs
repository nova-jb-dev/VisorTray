using VisorTray.Core.Bluetooth;
using Xunit;

namespace VisorTray.Tests;

public sealed class BluetoothBatteryEvaluatorTests
{
    [Fact]
    public void TryMatchAudioEndpoint_MatchesBluetoothHeadphonesAndHeadsetProfiles()
    {
        IReadOnlyList<BluetoothDeviceBattery> readings =
        [
            new("BTHENUM\\DEV_1", "WH-1000XM5 Hands-Free AG", 82),
            new("BTHLE\\DEV_2", "AirPods Pro", 40),
            new("BTHLE\\DEV_3", "MX Master 3S", 65)
        ];

        Assert.True(BluetoothBatteryEvaluator.TryMatchAudioEndpoint(
            "Headphones (WH-1000XM5 Stereo)", readings, out var sony));
        Assert.Equal(82, sony.BatteryPercent);

        Assert.True(BluetoothBatteryEvaluator.TryMatchAudioEndpoint(
            "Headset (AirPods Pro Hands-Free AG Audio)", readings, out var airpods));
        Assert.Equal(40, airpods.BatteryPercent);

        Assert.False(BluetoothBatteryEvaluator.TryMatchAudioEndpoint(
            "Speakers (Realtek(R) Audio)", readings, out _));
    }

    [Fact]
    public void TryMatchAudioEndpoint_IgnoresDisconnectedDevices()
    {
        IReadOnlyList<BluetoothDeviceBattery> readings =
        [
            new("BTHENUM\\DEV_1", "Bose QC45", 90, IsConnected: false)
        ];

        Assert.False(BluetoothBatteryEvaluator.TryMatchAudioEndpoint(
            "Headphones (Bose QC45 Stereo)", readings, out _));
    }

    [Theory]
    [InlineData(100, "🔋 100%", "#34D399", false)]
    [InlineData(45, "🔋 45%", "#F59E0B", false)]
    [InlineData(20, "🪫 20%", "#EF4444", true)]
    [InlineData(12, "🪫 12%", "#EF4444", true)]
    public void FormatBadge_ReturnsExpectedColorAndLowFlag(
        int pct,
        string expectedText,
        string expectedHex,
        bool expectedLow)
    {
        BluetoothBatteryBadge badge = BluetoothBatteryEvaluator.FormatBadge(pct);

        Assert.Equal(pct, badge.Percent);
        Assert.Equal(expectedText, badge.Text);
        Assert.Equal(expectedHex, badge.AccentHex);
        Assert.Equal(expectedLow, badge.IsLow);
    }

    [Fact]
    public void ObserveSnapshot_FiresLowBatteryOncePerChargeCycle_AndReArmsAfterChargeOrReconnect()
    {
        var evaluator = new BluetoothBatteryEvaluator();

        // Above threshold: no alert
        Assert.Empty(evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 35)]));

        // Drops to <= 20%: alerts once
        var first = evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 18)]);
        Assert.Single(first);
        Assert.Equal("WH-1000XM5", first[0].DeviceName);
        Assert.Equal(18, first[0].BatteryPercent);
        Assert.Equal("🪫", first[0].Glyph);

        // Stays low or bounces within hysteresis (21% -> 19%): no duplicate alert
        Assert.Empty(evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 17)]));
        Assert.Empty(evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 22)]));
        Assert.Empty(evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 19)]));

        // Charged above ReArmThreshold (25%): re-arms for next discharge cycle
        Assert.Empty(evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 60)]));
        var second = evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 15)]);
        Assert.Single(second);
        Assert.Equal(15, second[0].BatteryPercent);

        // Disconnected then reconnected low: re-arms and alerts once
        Assert.Empty(evaluator.ObserveSnapshot(Array.Empty<BluetoothDeviceBattery>()));
        var third = evaluator.ObserveSnapshot([new("id1", "WH-1000XM5", 14)]);
        Assert.Single(third);
    }

    [Fact]
    public void ObserveSnapshot_IgnoresZeroPercentSentinel()
    {
        var evaluator = new BluetoothBatteryEvaluator();
        Assert.Empty(evaluator.ObserveSnapshot([new("id1", "Mouse", 0)]));
    }

    [Fact]
    public void GetLowestConnectedBattery_AndSort_OrderUrgentDevicesFirst()
    {
        IReadOnlyList<BluetoothDeviceBattery> readings =
        [
            new("id1", "WH-1000XM6", 89),
            new("id2", "MX Master 3S", 20),
            new("id3", "Keychron K2", 55),
            new("id4", "Offline Earbuds", 5, IsConnected: false)
        ];

        var lowest = BluetoothBatteryEvaluator.GetLowestConnectedBattery(readings);
        Assert.NotNull(lowest);
        Assert.Equal("MX Master 3S", lowest!.DeviceName);
        Assert.Equal(20, lowest.BatteryPercent);

        var sorted = BluetoothBatteryEvaluator.SortConnectedByLowestBattery(readings);
        Assert.Equal(3, sorted.Count);
        Assert.Equal("MX Master 3S", sorted[0].DeviceName);
        Assert.Equal("Keychron K2", sorted[1].DeviceName);
        Assert.Equal("WH-1000XM6", sorted[2].DeviceName);

        Assert.Equal("🖱", BluetoothBatteryEvaluator.ClassifyDeviceGlyph("MX Master 3S"));
        Assert.Equal("⌨", BluetoothBatteryEvaluator.ClassifyDeviceGlyph("Keychron K2"));
        Assert.Equal("🎧", BluetoothBatteryEvaluator.ClassifyDeviceGlyph("WH-1000XM6"));
    }
}
