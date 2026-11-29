using System;
using RimLumen.Core.Mod;

namespace RimLumen.Core.Tests.Mod;

// RimLumenSettings.ResolvePackSync: the persisted pack selection against the pack the host really runs.
[LumenTestSuite]
public static class ShaderPackSyncTests
{
    [LumenFact]
    public static void AlignedSelectionKeepsEveryIdAndNeedsNoReload()
    {
        PackSyncDecision decision = RimLumenSettings.ResolvePackSync(false, "foggy", "Foggy", "foggy");
        Check(!decision.ShouldReload, "an already applied pack must not reload");
        Equal("Foggy", decision.SelectedPackId);
        Equal("Foggy", decision.AppliedPackId);
        Equal("Foggy", decision.EffectivePackId);
    }

    [LumenFact]
    public static void ChangedSelectionReloadsAndKeepsTheNewIds()
    {
        // Fresh settings have no applied pack, which also makes the first apply reload.
        PackSyncDecision first = RimLumenSettings.ResolvePackSync(false, null, "default", "default");
        Check(first.ShouldReload, "the first apply has no applied pack and must reload");
        Equal("default", first.SelectedPackId);
        Equal("default", first.AppliedPackId);
        Equal("default", first.EffectivePackId);

        PackSyncDecision switched = RimLumenSettings.ResolvePackSync(false, "default", "crisp", "default");
        Check(switched.ShouldReload, "a changed selection must reload");
        Equal("crisp", switched.SelectedPackId);
        Equal("crisp", switched.AppliedPackId);
        Equal("crisp", switched.EffectivePackId);
    }

    [LumenFact]
    public static void ForcedReloadReloadsAnAlignedSelection()
    {
        PackSyncDecision decision = RimLumenSettings.ResolvePackSync(true, "foggy", "foggy", "foggy");
        Check(decision.ShouldReload, "Reload/Recover must reload even when the id did not change");
        Equal("foggy", decision.AppliedPackId);
    }

    [LumenFact]
    public static void RuntimeFallbackWinsWithoutReloading()
    {
        // The host reverted a failing pack to the built-in default at record time: no reload, and every id follows
        // the live pack so the settings window, the sliders and the override keys stop addressing the failed one.
        PackSyncDecision decision = RimLumenSettings.ResolvePackSync(false, "broken", "broken", "default");
        Check(!decision.ShouldReload, "a host fallback must not reload the failed pack again");
        Equal("default", decision.SelectedPackId);
        Equal("default", decision.AppliedPackId);
        Equal("default", decision.EffectivePackId);
    }

    private static void Equal(string expected, string actual) =>
        Check(string.Equals(expected, actual, StringComparison.Ordinal), $"Expected '{expected}'; got '{actual}'.");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
