using RalFsrHelper.Host;
using Xunit;

namespace RalFsrHelper.Tests;

public class LoadedModulesTests
{
    [Fact]
    public void Graphics_api_uses_the_same_module_snapshot_and_log_text()
    {
        var dx12 = new[] { @"C:\Windows\System32\d3d12.dll", @"C:\Windows\System32\d3d11.dll" };
        Assert.Equal("DX12", LoadedModules.GraphicsApi(dx12, ""));

        var vulkanAndD3d12 = new[]
        {
            @"C:\Windows\System32\vulkan-1.dll", @"C:\Windows\System32\d3d12.dll",
        };
        Assert.Equal("Vulkan", LoadedModules.GraphicsApi(vulkanAndD3d12, "hkvkCreateDevice"));
        Assert.Equal("DX12", LoadedModules.GraphicsApi(vulkanAndD3d12, "no Vulkan device here"));

        var vulkanOnly = new[] { @"C:\Windows\System32\vulkan-1.dll" };
        Assert.Equal("Vulkan", LoadedModules.GraphicsApi(vulkanOnly, ""));
    }
}
