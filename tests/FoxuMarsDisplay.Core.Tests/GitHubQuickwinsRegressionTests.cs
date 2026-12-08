using FoxuMarsDisplay.Core.Backends;
using Xunit;

namespace FoxuMarsDisplay.Core.Tests;

public sealed class GitHubQuickwinsRegressionTests
{
    [Theory]
    [InlineData(0x1CBE, 0xA092, 462, 1920)]
    [InlineData(0x0525, 0xA4A7, 480, 1920)]
    [InlineData(0x0416, 0x5406, 480, 480)]
    [InlineData(0x0418, 0x5303, 480, 480)]
    [InlineData(0x0418, 0x5304, 480, 480)]
    [InlineData(0x0402, 0x3922, 480, 480)]
    public void UsbDisplayCatalog_IncludesUpdatedModelsAndDimensions(ushort vid, ushort pid, int expectedW, int expectedH)
    {
        var spec = UsbDisplayCatalog.FindByVidPid(vid, pid);
        Assert.NotNull(spec);
        Assert.Equal(expectedW, spec!.DefaultWidth);
        Assert.Equal(expectedH, spec.DefaultHeight);
    }

    [Fact]
    public void SerialCdcVmaxBackend_StreamEndMarkerOnCloseAndStripDuplicateEoi()
    {
        Assert.True(SerialCdcVmaxBackend.RequiresStreamEndMarkerOnClose(0x7792));
        Assert.False(SerialCdcVmaxBackend.RequiresStreamEndMarkerOnClose(0xF101));

        byte[] duplicated = [0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9, 0xFF, 0xD9];
        byte[] stripped = SerialCdcVmaxBackend.StripDuplicateJpegEoi(duplicated);
        Assert.Equal([0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9], stripped);

        byte[] single = [0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9];
        Assert.Equal(single, SerialCdcVmaxBackend.StripDuplicateJpegEoi(single));
    }

    [Theory]
    [InlineData("VALKYRIE_480*480_01", 480, 480)]
    [InlineData("MS_480x480", 480, 480)]
    [InlineData("VMAX_320*0960", 320, 960)]
    [InlineData("VMAX_320*960", 320, 960)]
    public void MsDisplayBackend_ResolvePanelSize_SupportsMultiResolutionVariants(string sn, int expectedW, int expectedH)
    {
        var (w, h, hz) = MsDisplayBackend.ResolvePanelSize(sn);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
        Assert.Equal(60, hz);
    }

    [Fact]
    public void Ms9132Protocol_BuildInitHidSequence_Assigns50MsDelayToPowerAndTransferCommands()
    {
        var seq = Ms9132Protocol.BuildInitHidSequence(360, 960, 0x01);
        Assert.True(seq.Count >= 3);
        Assert.All(seq.Where(s => s.Report[0] is 0xA6 or 0xB6), s => Assert.Equal(50, s.DelayAfterMs));
        Assert.All(seq.Where(s => s.Report[0] == 0xB5), s => Assert.Equal(0, s.DelayAfterMs));
    }
}
