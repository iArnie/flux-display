namespace FluxDisplay;

public sealed class ReportTests
{
    [Theory]
    [InlineData(null, 0xEE, 0xEE, 0xEE)]
    [InlineData(-10d, 0, 0, 0)]
    [InlineData(0d, 0, 0, 0)]
    [InlineData(1.25, 0, 1, 3)]
    [InlineData(42.3, 4, 2, 3)]
    [InlineData(99.9, 9, 9, 9)]
    [InlineData(120d, 9, 9, 9)]
    public void EncodesFieldsIndependentlyAndChecksumsThePayload(double? value, byte a, byte b, byte c)
    {
        byte[] digits = [a, b, c];
        byte[] blank = [0xEE, 0xEE, 0xEE];
        var left = DisplayDriver.BuildReport(value, null);
        var right = DisplayDriver.BuildReport(null, value);
        Assert.Equal(digits, left[6..9]);
        Assert.Equal(blank, left[9..12]);
        Assert.Equal(blank, right[6..9]);
        Assert.Equal(digits, right[9..12]);
        foreach (var packet in new[] { left, right })
        {
            Assert.Equal(13, packet.Length);
            Assert.Equal(new byte[] { 0, 0x55, 0xaa, 1, 1, 6 }, packet[..6]);
            Assert.Equal(packet[1..12].Sum(d => d) % 256, packet[12]);
        }
    }
}
