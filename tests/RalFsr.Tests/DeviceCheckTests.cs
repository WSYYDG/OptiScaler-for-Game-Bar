using RalFsrHelper.Core;
using Xunit;

namespace RalFsrHelper.Tests;

public class DeviceCheckTests
{
    [Fact]
    public void NVIDIA_is_supported_for_standard_mode()
    {
        var d = DeviceCheck.Classify("Desktop", "Intel Core i7-13700K", "NVIDIA GeForce RTX 4070 SUPER", "ASUS");
        Assert.Equal(DeviceSupport.Nvidia, d.Support);
        Assert.True(d.CanInstall);
        Assert.True(d.IsNvidia);
    }

    [Fact]
    public void Intel_only_stays_unsupported()
    {
        var d = DeviceCheck.Classify("Laptop", "Intel Core Ultra 7", "Intel(R) Iris(R) Xe Graphics", "Lenovo");
        Assert.Equal(DeviceSupport.Unsupported, d.Support);
        Assert.False(d.CanInstall);
        Assert.False(d.IsNvidia);
    }

    [Fact]
    public void An_AMD_RDNA3_device_is_still_supported()
    {
        var d = DeviceCheck.Classify("ROG Ally X", "AMD Ryzen AI Z2 Extreme", "AMD Radeon 890M", "ASUS");
        Assert.Equal(DeviceSupport.Supported, d.Support);
        Assert.True(d.CanInstall);
        Assert.False(d.IsNvidia);
    }

    [Fact]
    public void Hybrid_AMD_iGPU_plus_NVIDIA_dGPU_uses_the_NVIDIA_path()
    {
        var gpu = DeviceCheck.PickGpuName(new[]
        {
            "AMD Radeon(TM) 780M", "NVIDIA GeForce RTX 4060 Laptop GPU",
        });
        Assert.Equal("NVIDIA GeForce RTX 4060 Laptop GPU", gpu);
    }

    [Fact]
    public void NVIDIA_lite_block_is_about_standard_mode_even_when_fsr4_is_missing()
    {
        var nvidia = DeviceCheck.Classify("Desktop", "Intel Core i7-13700K", "NVIDIA GeForce RTX 4070 SUPER", "ASUS");

        Assert.Equal(
            "NVIDIA 显卡请用「标准模式」安装；FSR 4.1.2 Lite 仅适用于 AMD Radeon。",
            DeviceCheck.LiteModeBlockedReason(nvidia, fsr4Usable: false));
        Assert.Equal(
            "NVIDIA 显卡请用「标准模式」安装；FSR 4.1.2 Lite 仅适用于 AMD Radeon。",
            DeviceCheck.LiteModeBlockedReason(nvidia, fsr4Usable: true));
    }

    [Fact]
    public void Lite_only_blocks_for_missing_fsr4_on_other_graphics()
    {
        var amd = DeviceCheck.Classify("ROG Ally X", "AMD Ryzen AI Z2 Extreme", "AMD Radeon 890M", "ASUS");

        Assert.Equal("请先导入 FSR 4.1.2 文件。", DeviceCheck.LiteModeBlockedReason(amd, fsr4Usable: false));
        Assert.Null(DeviceCheck.LiteModeBlockedReason(amd, fsr4Usable: true));
    }

    [Fact]
    public void An_unsupported_gpu_blocks_a_pending_standard_install_too()
    {
        var intel = DeviceCheck.Classify("Laptop", "Intel Core Ultra 7", "Intel(R) Iris(R) Xe Graphics", "Lenovo");
        var reason = DeviceCheck.InstallModeBlockedReason(intel, standard: true, fsr4Usable: true);

        Assert.Equal(intel.Message, reason);
        Assert.NotNull(reason);
    }
}
