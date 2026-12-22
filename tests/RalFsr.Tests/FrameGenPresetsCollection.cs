using Xunit;

namespace RalFsrHelper.Tests;

/// <summary>These tests share FrameGenPresets' process-wide cache; run them one at a time.</summary>
[CollectionDefinition("FrameGenPresetsCache", DisableParallelization = true)]
public class FrameGenPresetsCollection
{
}
