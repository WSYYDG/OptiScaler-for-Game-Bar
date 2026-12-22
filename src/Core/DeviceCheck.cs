using System.Management;

namespace RalFsrHelper.Core;

public enum DeviceSupport
{
    /// <summary>AMD RDNA 3 / 3.5 graphics (Z1, Z1 Extreme, Z2, Z2 Extreme, Ryzen 7040/8040, Ryzen AI 300).</summary>
    Supported,

    /// <summary>Z2 Extreme in a ROG Xbox Ally X / X20: ASUS ships FSR 4.1 officially, but only for FSR 3.1+ games.</summary>
    OfficialDriver,

    /// <summary>AMD RDNA 2 graphics (Steam Deck, 6000-series APUs; not the Z2 A or Z2 Go, which are Supported). Lite runs; the GPU may not gain FPS.</summary>
    Experimental,

    /// <summary>NVIDIA graphics: use standard OptiScaler mode; FSR 4.1.2 Lite is AMD-only.</summary>
    Nvidia,

    /// <summary>No AMD Radeon graphics (Intel, NVIDIA). FSR 4's INT8 models need an AMD GPU.</summary>
    Unsupported,
}

public sealed record DeviceInfo(string Model, string Cpu, string Gpu, DeviceSupport Support, string Message, bool IsAsus)
{
    public string Summary => $"{Model} · {Cpu}";
    public bool CanInstall => Support != DeviceSupport.Unsupported;
    public bool IsNvidia => Support == DeviceSupport.Nvidia;

    /// <summary>How to open Game Bar on this handheld, for the widget's hints.</summary>
    public string GameBarHint => IsAsus ? "按 Armoury Crate 键打开 Game Bar" : "按 Win+G 打开 Game Bar";
}

/// <summary>Decides support by GPU family, so any AMD Radeon handheld works, not just the ROG Ally line.</summary>
public static class DeviceCheck
{
    private static readonly string[] Rdna3Apus =
    {
        "ryzen z1", "ryzen z2 extreme", "ryzen ai z2 extreme", "ryzen z2 ", "ryzen ai", // handheld + Strix/Krackan
        "7840u", "7640u", "7540u", "7840hs", "7640hs", "8840u", "8640u", "8540u", "8840hs", "8640hs", "8845hs",
        "8945hs", "7940hs", "8040",
    };

    private static readonly string[] Rdna2Apus =
    {
        "ryzen z2 a", "ryzen z2 go", "amd custom apu 0405", "amd custom apu 0932", // Xbox Ally, Legion Go S, Steam Deck
        "6800u", "6600u", "6800hs", "6900hs", "7735u", "7735hs", "7736u",
    };

    private static readonly string[] Rdna3Gpus = { "780m", "760m", "740m", "890m", "880m", "860m", "8060s", "8050s" };
    private static readonly string[] Rdna2Gpus = { "680m", "660m" };

    public static DeviceInfo Detect()
    {
        var cpu = (QueryFirst("SELECT Name FROM Win32_Processor", "Name") ?? "unknown processor").Trim();
        var maker = (QueryFirst("SELECT Manufacturer FROM Win32_ComputerSystem", "Manufacturer") ?? "").Trim();
        var model = DeviceName(maker);
        var gpu = PickGpuName(QueryAll("SELECT Name FROM Win32_VideoController", "Name")) ?? "unknown graphics";
        return Classify(model, cpu, gpu, maker);
    }

    /// <summary>
    /// On hybrid laptops (AMD iGPU + NVIDIA dGPU) prefer the discrete NVIDIA GPU: games are normally rendered on it.
    /// Picking Radeon there would wrongly open the AMD-only FSR4 Lite path. Falls back to AMD, then any controller.
    /// </summary>
    public static string? PickGpuName(IEnumerable<string> names)
    {
        var list = names.Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
        return list.FirstOrDefault(IsNvidiaGpuName)
               ?? list.FirstOrDefault(IsAmdGpuName)
               ?? list.FirstOrDefault();
    }

    private static bool IsNvidiaGpuName(string name) =>
        name.Contains("nvidia", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("geforce", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("quadro", StringComparison.OrdinalIgnoreCase);

    private static bool IsAmdGpuName(string name) =>
        name.Contains("radeon", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("amd", StringComparison.OrdinalIgnoreCase);

    /// <summary>The support decision itself, separate from the WMI queries so it can be tested.</summary>
    public static DeviceInfo Classify(string model, string cpu, string gpu, string maker)
    {
        var c = cpu.ToLowerInvariant();
        var g = gpu.ToLowerInvariant();
        var isAsus = maker.Contains("ASUS", StringComparison.OrdinalIgnoreCase);
        // Some AMD chips report "AMD Custom GPU 0405" (ROG Xbox Ally, Steam Deck) rather than "Radeon".
        var amdGraphics = IsAmdGpuName(gpu);
        var nvidiaGraphics = IsNvidiaGpuName(gpu);

        if (nvidiaGraphics)
        {
            return new DeviceInfo(model, cpu, gpu, DeviceSupport.Nvidia,
                "检测到 NVIDIA 显卡：请用「标准模式」安装 OptiScaler；FSR 4.1.2 Lite 只适用于 AMD 显卡。",
                isAsus);
        }

        if (!amdGraphics)
        {
            return new DeviceInfo(model, cpu, gpu, DeviceSupport.Unsupported,
                "这台设备不是 AMD Radeon 或 NVIDIA 显卡，暂不支持（Intel 不做）。安装已关闭。",
                isAsus);
        }

        var rdna2 = Rdna2Apus.Any(c.Contains) || Rdna2Gpus.Any(g.Contains);
        // ROG Xbox Ally (Z2 A) and Legion Go S (Z2 Go): RDNA 2, but supported (Drew, 2026-11-04). Steam Deck reports
        // the same "Custom APU 0405" as the Xbox Ally, so the ASUS maker check keeps it apart.
        var xboxAllyZ2A = isAsus && (c.Contains("ryzen z2 a") || c.Contains("amd custom apu 0405"));
        var legionGoSZ2Go = c.Contains("ryzen z2 go");
        if (xboxAllyZ2A || legionGoSZ2Go)
        {
            return new DeviceInfo(model, cpu, gpu, DeviceSupport.Supported,
                "受支持。OptiScaler 可在这台设备上运行。", isAsus);
        }
        if (rdna2)
        {
            return new DeviceInfo(model, cpu, gpu, DeviceSupport.Experimental,
                "实验性支持：RDNA 2 显卡能跑 OptiScaler，但比 FSR 3 更耗 GPU，部分游戏会变慢。请对比后选择更流畅的那个。", isAsus);
        }

        var zTwoExtreme = c.Contains("z2 extreme");
        var xboxAlly = isAsus && zTwoExtreme && (model.Contains("Xbox", StringComparison.OrdinalIgnoreCase) || model.Contains("RC73"));
        if (xboxAlly)
        {
            return new DeviceInfo(model, cpu, gpu, DeviceSupport.OfficialDriver,
                "华硕奥创中心 SE 的「更新中心 > 预览更新」提供 FSR 4.1，但只适用于 FSR 3.1 或更新的游戏。" +
                "本小组件还支持只提供 DLSS、XeSS 或 FSR 2 的游戏，奥创的开关升级不了那些。", isAsus);
        }

        // Everything else with Radeon graphics: RDNA 3 / 3.5 APUs by name, and unknown Radeon chips by default.
        var known = Rdna3Apus.Any(c.Contains) || Rdna3Gpus.Any(g.Contains);
        return new DeviceInfo(model, cpu, gpu, DeviceSupport.Supported,
            known ? "受支持。OptiScaler 可在这台设备上运行。"
                  : "受支持。这颗 Radeon 显卡不在已测试列表里，但 OptiScaler 应该能运行。", isAsus);
    }

    /// <summary>
    /// Why the non-standard (FSR 4.1.2 Lite) mode cannot proceed, or null when it can.
    /// The NVIDIA check comes first: an NVIDIA PC without FSR 4 files must be told to use Standard mode, not
    /// sent off to import AMD-only files.
    /// </summary>
    public static string? LiteModeBlockedReason(DeviceInfo device, bool fsr4Usable)
    {
        if (!device.CanInstall)
            return device.Message;
        if (device.IsNvidia)
            return "NVIDIA 显卡请用「标准模式」安装；FSR 4.1.2 Lite 仅适用于 AMD Radeon。";
        if (!fsr4Usable)
            return "请先导入 FSR 4.1.2 文件。";
        return null;
    }

    /// <summary>The same check for either pending install mode: unsupported hardware blocks both, Lite has the extra
    /// NVIDIA/missing-FSR4 rules, and Standard is always allowed on a supported device.</summary>
    public static string? InstallModeBlockedReason(DeviceInfo device, bool standard, bool fsr4Usable)
    {
        if (!device.CanInstall) return device.Message;
        return standard ? null : LiteModeBlockedReason(device, fsr4Usable);
    }

    /// <summary>A readable device name: Lenovo keeps it in SystemFamily ("Legion Go 8APU1"), others in Model.</summary>
    private static string DeviceName(string maker)
    {
        var model = (QueryFirst("SELECT Model FROM Win32_ComputerSystem", "Model") ?? "").Trim();
        var family = (QueryFirst("SELECT SystemFamily FROM Win32_ComputerSystem", "SystemFamily") ?? "").Trim();
        if (maker.Contains("LENOVO", StringComparison.OrdinalIgnoreCase) && family.Length > 0) return "Lenovo " + family;
        if (model.Length == 0) return "Unknown device";
        return maker.Length > 0 && !model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) &&
               !maker.Contains("ASUS", StringComparison.OrdinalIgnoreCase)
            ? $"{maker} {model}"
            : model;
    }

    private static string? QueryFirst(string wql, string property) => QueryAll(wql, property).FirstOrDefault();

    private static List<string> QueryAll(string wql, string property)
    {
        var values = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(wql);
            foreach (var obj in searcher.Get())
            {
                using (obj)
                {
                    var value = obj[property]?.ToString();
                    if (!string.IsNullOrWhiteSpace(value)) values.Add(value);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"WMI query failed ({wql}): {ex.Message}");
        }
        return values;
    }
}
