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
}
