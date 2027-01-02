using Jellyfin.Plugin.Zooid.Services.Conversion;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Conversion;

/// <summary>Which video hardware Jellyfin's playback settings name.</summary>
public sealed class HardwareVideoTests
{
    /// <summary>
    /// Hardware is off, its encoding is off, or ffmpeg has none of its encoders.
    /// True: files are encoded in software.
    /// False: a conversion would ask for hardware the admin never picked.
    /// </summary>
    [Fact]
    public void From_NotSetUp_IsSoftware()
    {
        Assert.Null(HardwareVideo.From(new EncodingOptions { HardwareAccelerationType = HardwareAccelerationType.none }, _ => true, false));
        Assert.Null(HardwareVideo.From(new EncodingOptions { HardwareAccelerationType = HardwareAccelerationType.nvenc, EnableHardwareEncoding = false }, _ => true, false));
        Assert.Null(HardwareVideo.From(new EncodingOptions { HardwareAccelerationType = HardwareAccelerationType.nvenc, EnableHardwareEncoding = true }, _ => false, false));
    }

    /// <summary>
    /// VA-API is picked, with its own device and an ffmpeg that has two of its encoders.
    /// True: only those two are used, on that device.
    /// False: a server with two cards would use the wrong one.
    /// </summary>
    [Fact]
    public void From_Vaapi_KeepsTheDeviceAndItsEncoders()
    {
        var hardware = HardwareVideo.From(
            new EncodingOptions { HardwareAccelerationType = HardwareAccelerationType.vaapi, EnableHardwareEncoding = true, VaapiDevice = "/dev/dri/renderD129", QsvDevice = "/other" },
            name => name is "h264_vaapi" or "hevc_vaapi" or "h264_nvenc",
            false)!;

        Assert.Equal(["h264_vaapi", "hevc_vaapi"], hardware.Encoders);
        Assert.Equal("/dev/dri/renderD129", hardware.Device);
    }
}
