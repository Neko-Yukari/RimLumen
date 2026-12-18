using System;
using System.Numerics;
using RimLumen.Core.Contracts;
using RimLumen.Core.ParticlesGpu;
using RimLumen.Core.Scene;
using Waylith.Rendering;

namespace RimLumen.Core.Tests.ParticlesGpu;

[LumenTestSuite]
public static class ParticleBatchingTests
{
    [LumenFact]
    public static void SmallEmitterComputeBatchRunMergesContiguousCompatibleEmittersOnly()
    {
        ParticleEmitterFrame activeA = MakeEmitter(id: 1, capacity: 1000, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame activeB = MakeEmitter(id: 2, capacity: 512, budget: 0, killBelowFloor: false, dt: 1f / 60f);
        ParticleEmitterFrame smallCap257 = MakeEmitter(id: 8, capacity: 257, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame smallCap1024 = MakeEmitter(id: 9, capacity: 1024, budget: 0, killBelowFloor: false, dt: 1f / 60f);
        ParticleEmitterFrame differentFloor = MakeEmitter(id: 3, capacity: 1000, budget: 1, killBelowFloor: true);
        ParticleEmitterFrame inactive = MakeEmitter(id: 4, capacity: 1000, budget: 0, killBelowFloor: false, dt: 0f);
        ParticleEmitterFrame large = MakeEmitter(id: 5, capacity: 2048, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame trailBound = MakeEmitter(id: 6, capacity: 1000, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame tailA = MakeEmitter(id: 7, capacity: 1000, budget: 1, killBelowFloor: false);

        ParticleEmitterFrame[] rows = [activeA, activeB, smallCap257, smallCap1024, differentFloor, inactive, large, trailBound, tailA];
        int[] trailIndices = [-1, -1, -1, -1, -1, -1, -1, 0, -1];

        Require(ParticleSimulationDispatch.Batch(rows, trailIndices, 0) == (4, 1, true),
            "Contiguous active non-trail small emitters (<= 1024) must always batch on single-group phase 0 regardless of heterogeneous sizes.");
        Require(ParticleSimulationDispatch.Batch(rows, trailIndices, 4) == (1, 1, true),
            "KillBelowFloor mismatch or inactive next emitter must terminate the batch.");
        Require(ParticleSimulationDispatch.Batch(rows, trailIndices, 8) == (1, 1, true),
            "Trailing small emitter after trail/large boundary starts its own run of 1.");

        ParticleEmitterFrame[] homogeneous1000 = [activeA, MakeEmitter(id: 10, capacity: 1000, budget: 0, killBelowFloor: false), MakeEmitter(id: 11, capacity: 1000, budget: 0, killBelowFloor: false)];
        Require(ParticleSimulationDispatch.Batch(homogeneous1000, [-1, -1, -1], 0) == (3, 1, true),
            "Homogeneous 1000-slot small emitters must stay on Tiles=1 (phase 0) instead of splitting into 4 tiles.");
    }

    [LumenFact]
    public static void LargeEmitterComputeBatchingRespectsTileBoundariesAndEqualTileRuns()
    {
        Require(ParticleSimulationDispatch.Batch([MakeEmitter(1, 1024, 1, false)], [-1], 0).Tiles == 1, "1024 stays single-tile.");
        Require(ParticleSimulationDispatch.Batch([MakeEmitter(2, 1025, 1, false)], [-1], 0).Tiles == 5, "1025 enters 256-slot tiling (5 tiles).");
        Require(ParticleSimulationDispatch.Batch([MakeEmitter(3, 131071, 1, false)], [-1], 0).Tiles == 512, "131071 uses 512 tiles.");
        Require(ParticleSimulationDispatch.Batch([MakeEmitter(4, 131072, 1, false)], [-1], 0).Tiles == 512, "131072 uses 512 tiles.");
        Require(ParticleSimulationDispatch.Batch([MakeEmitter(5, 131073, 1, false)], [-1], 0).Tiles == 513, "131073 uses 513 tiles.");

        ParticleEmitterFrame largeA = MakeEmitter(10, 2048, 0, false);
        ParticleEmitterFrame largeB = MakeEmitter(11, 1850, 1, false);
        ParticleEmitterFrame largeDiffTiles = MakeEmitter(12, 4096, 1, false);
        ParticleEmitterFrame[] rows = [largeA, largeB, largeDiffTiles];
        int[] trails = [-1, -1, -1];

        Require(ParticleSimulationDispatch.Batch(rows, trails, 0) == (2, 8, true),
            "Contiguous large emitters sharing the same 256-slot tile grid must batch across Y rows.");
        Require(ParticleSimulationDispatch.Batch(rows, trails, 2) == (1, 16, true),
            "Mismatched tile count must split the large-emitter batch.");
    }

    [LumenFact]
    public static void BillboardDrawBatchRunMergesAdjacentCompatibleEqualCapacityEmitters()
    {
        using var texA = Texture2D.CreateUnbacked(1, 1);
        using var texB = Texture2D.CreateUnbacked(1, 1);

        ParticleEmitterFrame baseRow = MakeEmitter(id: 1, capacity: 1000, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame sameRow = MakeEmitter(id: 2, capacity: 1000, budget: 5, killBelowFloor: true);
        ParticleEmitterFrame diffBlend = baseRow with { InstanceId = 3, Blend = LumenBlendMode.AlphaBlend };
        ParticleEmitterFrame diffCap = MakeEmitter(id: 4, capacity: 500, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame diffTint = baseRow with { InstanceId = 5, MaterialTint = new Vector4(0.5f, 1f, 1f, 1f) };
        ParticleEmitterFrame diffTex = baseRow with { InstanceId = 6 };
        ParticleEmitterFrame diffMap = baseRow with { InstanceId = 7, MapIndex = 2 };

        ParticleEmitterFrame[] rows = [baseRow, sameRow, diffBlend, diffCap, diffTint, diffTex, diffMap];
        bool[] present = [true, true, true, true, true, true, true];
        Texture[] textures = [texA, texA, texA, texA, texA, texB, texA];
        bool[] srgb = [false, false, false, false, false, false, false];

        Require(ParticleGpuDrawResources.CountBillboardBatchRun(rows, present, textures, srgb, currentMapIndex: 0, startIndex: 0) == 2,
            "Adjacent matching-capacity matching-material emitters must batch regardless of budget or KillBelowFloor.");

        ParticleEmitterFrame[] texSplit = [baseRow, diffTex];
        Require(ParticleGpuDrawResources.CountBillboardBatchRun(texSplit, [true, true], [texA, texB], [false, false], 0, 0) == 1,
            "Different bound textures must split the draw batch.");

        ParticleEmitterFrame[] mapSplit = [baseRow, diffMap];
        Require(ParticleGpuDrawResources.CountBillboardBatchRun(mapSplit, [true, true], [texA, texA], [false, false], 0, 0) == 1,
            "Emitter invisible on current map must terminate the contiguous batch.");
    }

    [LumenFact]
    public static void MaxActiveInstancesInRunTrimsOverProvisionedRunsAndSkipsUnspawned()
    {
        ParticleEmitterFrame emptyA = MakeEmitter(1, 1000, 0, false) with { ActiveInstances = 0 };
        ParticleEmitterFrame emptyB = MakeEmitter(2, 1000, 0, false) with { ActiveInstances = 0 };
        Require(ParticleGpuDrawResources.MaxActiveInstancesInRun([emptyA, emptyB], 0, 2) == 0,
            "Runs with no spawned particles must resolve to 0 instances so drawing is skipped.");

        ParticleEmitterFrame sparseA = MakeEmitter(3, 1000, 0, false) with { ActiveInstances = 120 };
        ParticleEmitterFrame sparseB = MakeEmitter(4, 1000, 0, false) with { ActiveInstances = 400 };
        ParticleEmitterFrame unclamped = MakeEmitter(5, 1000, 0, false) with { ActiveInstances = 2500 };
        Require(ParticleGpuDrawResources.MaxActiveInstancesInRun([sparseA, sparseB, emptyA], 0, 3) == 400,
            "Batched run stride must be capped to the highest ActiveInstances across the merged rows.");
        Require(ParticleGpuDrawResources.MaxActiveInstancesInRun([sparseA, unclamped], 0, 2) == 1000,
            "ActiveInstances above Slots.Y must clamp to emitter capacity.");
    }

    private static ParticleEmitterFrame MakeEmitter(int id, int capacity, int budget, bool killBelowFloor, float dt = 1f / 60f)
    {
        var p = new GpuEmitterParams
        {
            Slots = new Vector4(0f, capacity, budget, 0f),
            State = new Vector4(dt, 0.5f, 0f, 1f),
        };
        return new ParticleEmitterFrame(id, p, Array.Empty<GpuCurveSample>(), null, LumenBlendMode.Additive, MapIndex: 0, KillBelowFloor: killBelowFloor);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
