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
        ParticleEmitterFrame differentFloor = MakeEmitter(id: 3, capacity: 1000, budget: 1, killBelowFloor: true);
        ParticleEmitterFrame inactive = MakeEmitter(id: 4, capacity: 1000, budget: 0, killBelowFloor: false, dt: 0f);
        ParticleEmitterFrame large = MakeEmitter(id: 5, capacity: 2048, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame trailBound = MakeEmitter(id: 6, capacity: 1000, budget: 1, killBelowFloor: false);
        ParticleEmitterFrame tailA = MakeEmitter(id: 7, capacity: 1000, budget: 1, killBelowFloor: false);

        ParticleEmitterFrame[] rows = [activeA, activeB, differentFloor, inactive, large, trailBound, tailA];
        int[] trailIndices = [-1, -1, -1, -1, -1, 0, -1];

        Require(ParticleSimulationDispatch.CountSmallEmitterBatchRun(rows, trailIndices, 0) == 2,
            "Contiguous active non-trail small emitters with matching KillBelowFloor must batch together.");
        Require(ParticleSimulationDispatch.CountSmallEmitterBatchRun(rows, trailIndices, 2) == 1,
            "KillBelowFloor mismatch or inactive next emitter must terminate the batch.");
        Require(ParticleSimulationDispatch.CountSmallEmitterBatchRun(rows, trailIndices, 6) == 1,
            "Trailing small emitter after trail/large boundary starts its own run of 1.");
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

        // Confirm split at texture difference and map visibility boundary.
        ParticleEmitterFrame[] texSplit = [baseRow, diffTex];
        Require(ParticleGpuDrawResources.CountBillboardBatchRun(texSplit, [true, true], [texA, texB], [false, false], 0, 0) == 1,
            "Different bound textures must split the draw batch.");

        ParticleEmitterFrame[] mapSplit = [baseRow, diffMap];
        Require(ParticleGpuDrawResources.CountBillboardBatchRun(mapSplit, [true, true], [texA, texA], [false, false], 0, 0) == 1,
            "Emitter invisible on current map must terminate the contiguous batch.");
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
