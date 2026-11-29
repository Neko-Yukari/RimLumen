using System;
using System.Numerics;
using RimLumen.Core.Contracts;
using RimLumen.Core.ParticlesGpu;
using RimLumen.Core.Rendering;
using RimLumen.Core.Scene;

namespace RimLumen.Core.Tests.ParticlesGpu;

[LumenTestSuite]
public static class ParticleEngineTests
{
    [LumenFact]
    public static void PhaseACaptureFreezesMaterialSeparatelyFromVertexFactors()
    {
        using var engine = new LumenGpuParticleEngine(8);
        var spec = new EmitterSpec { Name = "material", MaxParticles = 8,
            StartColor = new Vector4(0.4f), MaterialTint = new Vector4(0.5f),
            ColorSpace = LumenColorSpace.Linear, HdrIntensity = 3f };
        int id = engine.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
        engine.UpdateInstance(id, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), false, 2f, 1f);
        engine.CaptureMainThread(Frame(0));
        ParticleEmitterFrame row = engine.CapturedFrame!.Emitters[0];
        Require(row.MaterialTint == spec.MaterialTint && row.ColorSpace == LumenColorSpace.Linear,
            "Capture must freeze the material tint and mode for the real draw path.");
        Require(row.Parameters.StartColor == spec.StartColor && row.Parameters.Appearance.Z == 3f && row.Parameters.State.W == 2f,
            "GPU vertex factors must retain raw StartColor and both intensity scales, without material tint folding.");
    }

    [LumenFact]
    public static void P2A6RateParameterReachesGpuScheduler()
    {
        using var engine = new LumenGpuParticleEngine(32);
        var asset = new EffectAsset
        {
            EffectId = "rate-param", DefaultDuration = 10f,
            Nodes = new[] { new EffectNodeSpec { Name = "gpu", Emitter = new EmitterSpec
            {
                Name = "rate", MaxParticles = 32, Looping = true, Duration = 1f, RateOverTime = 4f,
                StartLifetimeMin = 10f, StartLifetimeMax = 10f,
            } } },
        };
        var service = SceneAndLighting.VfxTestData.Service(asset);
        service.GpuEngineProvider = () => engine;
        using var handle = service.Play(new LumenPlayRequest { EffectId = asset.EffectId, MapIndex = 7 });
        handle.SetParam("rate", 3f);
        SceneAndLighting.VfxTestData.Step(service, 0.25f);
        engine.CaptureMainThread(Frame(0.25f));
        Require(engine.CapturedFrame!.Emitters[0].Parameters.Slots.Z == 3f, "Rate 4 times multiplier 3 for 0.25s must admit 3 particles, not 1.");
        handle.SetParam("rate", 0f);
        SceneAndLighting.VfxTestData.Step(service, 0.25f);
        engine.CaptureMainThread(Frame(0.25f, 1));
        Require(engine.CapturedFrame!.Emitters[0].Parameters.Slots.Z == 0f, "Rate zero must stop scheduled rate emission.");
    }

    [LumenFact]
    public static void ShapeLocalGpuUploadPreservesNodeAndShapeFramesSeparately()
    {
        using var engine = new LumenGpuParticleEngine(8);
        var spec = new EmitterSpec
        {
            Name = "shape-upload", MaxParticles = 8, ShapePosition = new Vector3(1f, 2f, 3f),
            ShapeRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f),
            ShapeScale = new Vector3(5f, 6f, 7f),
        };
        engine.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.CreateTranslation(10f, 20f, 30f), Quaternion.Identity), -1, false, 1u);
        engine.CaptureMainThread(Frame(0));
        GpuEmitterParams p = engine.CapturedFrame!.Emitters[0].Parameters;
        Require(p.ShapePosition == new Vector4(1f, 2f, 3f, 0f) && p.ShapeScale == new Vector4(5f, 6f, 7f, 0f),
            "Shape position/scale must upload in the node-local frame, not premultiply the node matrix.");
        Require(p.ShapeRotation == new Vector4(0f, 0f, spec.ShapeRotation.Z, spec.ShapeRotation.W)
            && p.World.M14 == 10f && p.World.M24 == 20f && p.World.M34 == 30f && p.Appearance.W == 1f,
            "Quaternion xyzw and node matrix/size scale must remain independent.");
    }

    [LumenFact]
    public static void P2A3fGpuCaptureCarriesDeterminantSizeScale()
    {
        using var engine = new LumenGpuParticleEngine(8);
        engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.CreateScale(-2f, 4f, 8f), Quaternion.Identity), -1, false, 1u);
        engine.CaptureMainThread(Frame(0));
        Require(MathF.Abs(engine.CapturedFrame!.Emitters[0].Parameters.Appearance.W - 4f) < 0.0001f,
            "Appearance.w must carry cbrt(abs(det(World3x3))) = 4, including mirrored transforms.");
    }

    [LumenFact]
    public static void DensityBudgetsMatchCpuAcrossUnevenSubparticleSteps()
    {
        float originalDensity = RimLumenRenderHost.ParticleDensityScale;
        try
        {
            RimLumenRenderHost.ParticleDensityScale = 0.5f;
            var spec = new EmitterSpec
            {
                Name = "density-rate", MaxParticles = 64, Looping = true, Duration = 1,
                RateOverTime = 4, StartLifetimeMin = 20, StartLifetimeMax = 20,
            };
            var cpu = new CpuParticleSimulator();
            cpu.AcquireEmitter(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), 1u);
            using var gpu = new LumenGpuParticleEngine(64);
            gpu.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);

            Require(DensityStep(cpu, gpu, 0.125f, 0) == 0, "A half-rate subparticle step must retain its fraction.");
            Require(DensityStep(cpu, gpu, 0.375f, 1) == 1, "The retained fraction must produce one particle.");
            Require(DensityStep(cpu, gpu, 0.25f, 2) == 0, "An unscaled budget of one at half density must not round up.");
            Require(DensityStep(cpu, gpu, 0.125f, 3) == 0, "An uneven subparticle step must retain its fraction.");
            Require(DensityStep(cpu, gpu, 0.125f, 4) == 1, "The remaining fraction must produce the second particle.");
            Require(cpu.LiveParticleCount == 2, "One second at rate four and half density emits two particles.");
        }
        finally
        {
            RimLumenRenderHost.ParticleDensityScale = originalDensity;
        }
    }

    [LumenFact]
    public static void HalfDensityRetainsFractionsWhenEveryStepIsBelowOneParticle()
    {
        float originalDensity = RimLumenRenderHost.ParticleDensityScale;
        try
        {
            RimLumenRenderHost.ParticleDensityScale = 0.5f;
            var spec = new EmitterSpec
            {
                Name = "density-subparticle", MaxParticles = 64, Looping = true, Duration = 1,
                RateOverTime = 4, StartLifetimeMin = 20, StartLifetimeMax = 20,
            };
            var cpu = new CpuParticleSimulator();
            cpu.AcquireEmitter(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), 1u);
            using var gpu = new LumenGpuParticleEngine(64);
            gpu.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);

            Require(DensityStep(cpu, gpu, 0.125f, 0) == 0, "First quarter-particle remains fractional.");
            Require(DensityStep(cpu, gpu, 0.125f, 1) == 0, "Second quarter-particle remains fractional.");
            Require(DensityStep(cpu, gpu, 0.125f, 2) == 0, "Third quarter-particle remains fractional.");
            Require(DensityStep(cpu, gpu, 0.125f, 3) == 1, "Four fractional steps emit exactly one particle.");
        }
        finally
        {
            RimLumenRenderHost.ParticleDensityScale = originalDensity;
        }
    }

    [LumenFact]
    public static void DensityBurstBudgetsMatchCpuSharedCeilingCarry()
    {
        float originalDensity = RimLumenRenderHost.ParticleDensityScale;
        try
        {
            RimLumenRenderHost.ParticleDensityScale = 0.5f;
            var spec = new EmitterSpec
            {
                Name = "density-bursts", MaxParticles = 64, Looping = true, Duration = 1,
                Bursts = new[] { new ParticleBurstSpec(0f, 1), new ParticleBurstSpec(0.5f, 5), new ParticleBurstSpec(1f, 3) },
                StartLifetimeMin = 20, StartLifetimeMax = 20,
            };
            var cpu = new CpuParticleSimulator();
            cpu.AcquireEmitter(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), 1u);
            using var gpu = new LumenGpuParticleEngine(64);
            gpu.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);

            Require(DensityStep(cpu, gpu, 0.25f, 0) == 1, "The fresh count1 at half density admits ceil(.5)=1 and retains -.5.");
            Require(DensityStep(cpu, gpu, 0.25f, 1) == 2, "The next count5 consumes the shared carry: ceil(-.5+2.5)=2.");
            int crossed = DensityStep(cpu, gpu, 1.5f, 2);
            Console.WriteLine($"Shared burst carry frame2: CPU/GPU={crossed}, expected=7; cumulative authored counts19 * .5 -> ceil9.5=10, previous admitted3.");
            Require(crossed == 7, "Crossed counts1,1,5,3,3 add13 at half density: ceil6.5=7 from zero carry, not independently rounded8.");
        }
        finally
        {
            RimLumenRenderHost.ParticleDensityScale = originalDensity;
        }
    }

    [LumenFact]
    public static void ProbabilityDecisionsMatchCpuAndGpuForSameNodeSeed()
    {
        float originalDensity = RimLumenRenderHost.ParticleDensityScale;
        try
        {
            RimLumenRenderHost.ParticleDensityScale = 1f;
            var spec = new EmitterSpec { Name = "probability-backends", MaxParticles = 64, Duration = 1f, Looping = true,
                StartLifetimeMin = 20f, StartLifetimeMax = 20f,
                Bursts = new[] { new ParticleBurstSpec(.25f, 2, .5f), new ParticleBurstSpec(.75f, 3, .5f) } };
            var cpu = new CpuParticleSimulator();
            cpu.AcquireEmitter(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), 123u);
            using var gpu = new LumenGpuParticleEngine(64);
            gpu.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 123u);
            DensityStep(cpu, gpu, .25f, 0);
            DensityStep(cpu, gpu, .5f, 1);
            DensityStep(cpu, gpu, .5f, 2);
            DensityStep(cpu, gpu, .5f, 3);
        }
        finally { RimLumenRenderHost.ParticleDensityScale = originalDensity; }
    }

    private static int DensityStep(CpuParticleSimulator cpu, LumenGpuParticleEngine gpu, float dt, ulong frameIndex)
    {
        int before = cpu.LiveParticleCount;
        cpu.CaptureMainThread(Frame(dt, frameIndex));
        gpu.CaptureMainThread(Frame(dt, frameIndex));
        int budget = (int)gpu.CapturedFrame!.Emitters[0].Parameters.Slots.Z;
        Require(cpu.LiveParticleCount - before == budget,
            $"Frame {frameIndex}: CPU emitted {cpu.LiveParticleCount - before}; GPU budget {budget}.");
        return budget;
    }

    [LumenFact]
    public static void CaptureKeepsEarlierSnapshotsImmutableWhenRowsAreReusedAndCompacted()
    {
        using var engine = new LumenGpuParticleEngine(16);
        int first = engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
        int second = engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.CreateTranslation(2, 0, 0), Quaternion.Identity), -1, false, 1u);
        engine.CaptureMainThread(Frame(0.25f, 0));
        ParticleFrame previous = engine.CapturedFrame!;

        engine.DestroyInstance(first, immediate: true);
        engine.UpdateInstance(second, new LumenEmitterTransform(Matrix4x4.CreateTranslation(7, 0, 0), Quaternion.Identity), emitting: true, 1f, 1f);
        engine.CaptureMainThread(Frame(0.125f, 1));
        ParticleFrame current = engine.CapturedFrame!;

        Require(previous.Emitters.Length == 2 && previous.Clears.Length == 0, "A queued snapshot must retain its own row and clear arrays.");
        Require(previous.Emitters[0].InstanceId == first && previous.Emitters[1].Parameters.World.M14 == 2f,
            "Later capture must not overwrite emitter identities or transforms in a queued snapshot.");
        Require(current.Emitters.Length == 1 && current.Emitters[0].InstanceId == second &&
            current.Emitters[0].Parameters.World.M14 == 7f && current.Emitters[0].Parameters.Tables.X == 0f,
            "The next snapshot must compact the surviving emitter into its new draw row.");
        Require(current.Clears.Length == 1, "The removed range must travel with the new snapshot only.");
    }

    [LumenFact]
    public static void IdleConstructorAndCaptureNeedNoGpuContext()
    {
        using var engine = new LumenGpuParticleEngine(8);
        Require(!engine.HasActiveWork, "A fresh engine must be idle.");
        engine.CaptureMainThread(Frame(0));
        Require(!engine.HasActiveWork, "An empty capture must remain idle.");
    }

    [LumenFact]
    public static void DrainStopsLoopingEmitterAndReleasesCapacityWithoutGpu()
    {
        using var engine = new LumenGpuParticleEngine(8);
        int id = engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
        Require(id >= 0, "Runtime IDs must be non-negative.");
        engine.CaptureMainThread(Frame(0.1f));
        engine.DestroyInstance(id);
        engine.CaptureMainThread(Frame(0.5f, 1));
        Require(engine.HasActiveWork, "Particles must survive before maximum lifetime elapses.");
        engine.DestroyInstance(id);
        engine.UpdateInstance(id, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), true, 1f, 1f);
        engine.CaptureMainThread(Frame(0.5f, 2));
        Require(!engine.HasActiveWork, "Repeated destroy/update must not restart a draining emitter.");
        int replacement = engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
        Require(replacement > id, "Reclaimed ranges must not resurrect stale runtime IDs.");
    }

    [LumenFact]
    public static void ImmediateDestroyReclaimsOnlyAtNextCapture()
    {
        using var engine = new LumenGpuParticleEngine(8);
        int id = engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
        engine.DestroyInstance(id, immediate: true);
        Require(engine.HasActiveWork, "Removal remains pending until capture.");
        engine.CaptureMainThread(Frame(0));
        Require(!engine.HasActiveWork, "Immediate removal must not wait for lifetime.");
        engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
    }

    [LumenFact]
    public static void NonLoopingEmitterDrainsAfterFinalSpawn()
    {
        using var engine = new LumenGpuParticleEngine(8);
        int id = engine.CreateInstance(new EmitterSpec
        {
            Name = "one-shot", MaxParticles = 8, Duration = 0.25f,
            Bursts = new[] { new ParticleBurstSpec(0f, 8) }, StartLifetimeMin = 1, StartLifetimeMax = 1
        }, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
        engine.CaptureMainThread(Frame(2));
        engine.CaptureMainThread(Frame(2, 1));
        Require(engine.HasActiveWork, "A spent schedule keeps its slots until the owner destroys it.");
        engine.DestroyInstance(id);
        engine.CaptureMainThread(Frame(0.5f, 2));
        Require(engine.HasActiveWork, "Final particles must remain during drain.");
        engine.CaptureMainThread(Frame(0.5f, 3));
        Require(!engine.HasActiveWork, "A destroyed emitter must return to idle.");
    }

    [LumenFact]
    public static void DestroyingUnknownOrAlreadyRemovedIdsIsHarmless()
    {
        using var engine = new LumenGpuParticleEngine(8);
        engine.DestroyInstance(123);
        int id = engine.CreateInstance(Looping(), new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), -1, false, 1u);
        engine.DestroyInstance(id, true);
        engine.CaptureMainThread(Frame(0));
        engine.DestroyInstance(id);
        engine.UpdateInstance(id, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), true, 1f, 1f);
        Require(!engine.HasActiveWork, "An expired handle must not recreate work.");
    }

    [LumenFact]
    public static void RetiringDroppedLastFrameUnblocksIdleWithoutDiscardingNewerFrames()
    {
        var queue = new ParticleFrameQueue();
        var dropped = new ParticleQueuedFrame(new ParticleFrame(Frame(0, 41),
            Array.Empty<ParticleEmitterFrame>(), Array.Empty<GpuForceField>(), Array.Empty<EmitterSlotRange>()),
            Array.Empty<Waylith.Rendering.Texture>(), Array.Empty<bool>());
        var newer = dropped with { Snapshot = dropped.Snapshot with { Context = Frame(0, 42) } };
        queue.Enqueue(dropped);
        queue.Enqueue(newer);
        queue.Retire(41);
        Require(!queue.IsEmpty, "Retiring a dropped frame must preserve the newer captured frame.");
        Require(!queue.TryTake(41, out _), "A dropped frame must not be simulated later.");
        Require(queue.TryTake(42, out var actual) && ReferenceEquals(actual, newer), "The exact newer snapshot must remain available.");
        queue.Retire(42);
        Require(queue.IsEmpty, "Retiring an already consumed frame must be harmless.");
        queue.Enqueue(dropped);
        queue.Retire(41);
        Require(queue.IsEmpty, "The last dropped active frame must not prevent idle GPU release.");
    }

    [LumenFact]
    public static void QueueTakeAndRetireAreEachIdempotent()
    {
        var queue = new ParticleFrameQueue();
        var frame = new ParticleQueuedFrame(new ParticleFrame(Frame(0, 7),
            Array.Empty<ParticleEmitterFrame>(), Array.Empty<GpuForceField>(), Array.Empty<EmitterSlotRange>()),
            Array.Empty<Waylith.Rendering.Texture>(), Array.Empty<bool>());
        queue.Enqueue(frame);
        queue.Retire(7);
        queue.Retire(7);
        Require(queue.IsEmpty, "Retiring the same frame twice must not leave state behind.");
        Require(!queue.TryTake(7, out _), "A retired frame must not be taken later.");
        queue.Enqueue(frame);
        Require(queue.TryTake(7, out ParticleQueuedFrame? taken) && ReferenceEquals(taken, frame),
            "The queued snapshot must come back once.");
        Require(!queue.TryTake(7, out _), "A second TryTake of a consumed frame is a miss, not a duplicate.");
    }

    [LumenFact]
    public static void RetiringARecordedEngineFrameRestoresNothing()
    {
        using var engine = new LumenGpuParticleEngine(16);
        var identity = new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity);
        int first = engine.CreateInstance(Looping(), identity, -1, false, 1u);
        int second = engine.CreateInstance(Looping(), identity, -1, false, 2u);
        engine.CaptureMainThread(Frame(0.25f, 0));
        engine.MarkFrameEnqueued(0);
        engine.CompleteRecordedFrame(0);

        engine.DestroyInstance(first, immediate: true);
        engine.CaptureMainThread(Frame(0.25f, 1));
        Require(engine.CapturedFrame!.Clears is [var clear] && clear == new EmitterSlotRange(0, 8),
            "Frame 1 must carry the destroyed [0, 8) range.");

        // Late retirement of a frame the render thread already recorded: the queue has no entry and the recorded dt and
        // clears are consumed, so both calls are no-ops and nothing is replayed into the next capture.
        engine.RetireFrame(0);
        engine.RetireFrame(0);
        engine.CaptureMainThread(Frame(0.25f, 2));
        Require(engine.CapturedFrame!.Clears is [var kept] && kept == new EmitterSlotRange(0, 8),
            "A retire after recording must not duplicate or drop the pending clear.");
        Require(engine.CapturedFrame.Emitters.Length == 1, "Only the surviving emitter row is captured.");
        // Frames 1 and 2 were captured but never enqueued, so this row accumulates both 0.25 s steps; a restore of
        // frame 0's consumed 0.25 s would make it 0.75 s.
        Require(MathF.Abs(engine.CapturedFrame.Emitters[0].Parameters.State.X - 0.5f) < 1e-6f,
            $"A late retire must not replay a consumed dt; got {engine.CapturedFrame.Emitters[0].Parameters.State.X}s.");
        engine.DestroyInstance(second, immediate: true);
    }

    [LumenFact]
    public static void LifecycleMidFrameRestartUsesOnlyRemainingTimeOnBothTiers()
    {
        var asset = new EffectAsset { EffectId = "particles.mid-frame",
            Nodes = [new() { Name = "cpu", Emitter = SceneAndLighting.VfxTestData.Emitter(rate: 100f, tier: LumenParticleTier.L1_NativeCpu) },
                     new() { Name = "gpu", Emitter = SceneAndLighting.VfxTestData.Emitter(rate: 100f) }],
            States = [new() { Name = "wait", Duration = 0.120f, Next = "emit" }, new() { Name = "emit", Nodes = ["cpu", "gpu"], Loop = true }] };
        var service = SceneAndLighting.VfxTestData.Service(asset);
        using var gpu = new LumenGpuParticleEngine(128);
        service.GpuEngineProvider = () => gpu;
        using var handle = service.Play(new LumenPlayRequest { EffectId = asset.EffectId, MapIndex = 7 });
        var frame = Frame(8f / 60);
        Require(service.Simulator.HasActiveWork, "The dormant L1 acquisition waits for the capture that applies it.");
        ILumenFrameContributor[] contributors = [service, service.Simulator, gpu];
        foreach (var contributor in contributors)
            if (contributor.HasActiveWork) contributor.CaptureMainThread(frame);
        int cpuBirths = service.Simulator.LiveParticleCount;
        var row = gpu.CapturedFrame!.Emitters[0].Parameters;
        Require(cpuBirths == 1 && row.Slots.Z == 1 && MathF.Abs(row.WorldPhysics.X - (8f / 60 - 0.120f)) < 1e-6f,
            $"Expected L1/L2 births 1/1, node age 0.01333s; actual {cpuBirths}/{row.Slots.Z}, age {row.WorldPhysics.X}s.");
    }

    [LumenFact]
    public static void InitialStateCanWaitPastDurationBeforeTrigger()
    {
        using var engine = new LumenGpuParticleEngine(8);
        var asset = new EffectAsset
        {
            EffectId = "gpu.wait-trigger", Nodes = new[]
            {
                new EffectNodeSpec { Name = "waiting", Emitter = new EmitterSpec
                {
                    Name = "waiting", MaxParticles = 8, Duration = 0.25f,
                    Bursts = new[] { new ParticleBurstSpec(0f, 8) }, StartLifetimeMin = 1f, StartLifetimeMax = 1f,
                } },
            },
            States = new[]
            {
                new EffectStateSpec { Name = "idle", Loop = true },
                new EffectStateSpec { Name = "burst", Nodes = new[] { "waiting" }, Loop = true },
            },
        };
        var service = SceneAndLighting.VfxTestData.Service(asset);
        service.GpuEngineProvider = () => engine;
        using var handle = service.Play(new LumenPlayRequest { MapIndex = 111, EffectId = asset.EffectId });
        engine.CaptureMainThread(Frame(2f));
        engine.CaptureMainThread(Frame(2f, 1));
        Require(engine.HasActiveWork, "A node outside the initial state must not expire before its state is entered.");
        handle.GoTo("burst");
        engine.CaptureMainThread(Frame(0.25f, 2));
        float births = engine.CapturedFrame!.Emitters[0].Parameters.Slots.Z;
        Require(births == 8f, $"GoTo before a standalone capture must request all 8 time-zero births, got {births}.");
    }

    [LumenFact]
    public static void PulseOnTheFrameTheEffectEndsStillSpawnsOnL2()
    {
        using var engine = new LumenGpuParticleEngine(16);
        var asset = new EffectAsset
        {
            EffectId = "gpu.end-pulse", DefaultDuration = 1f,
            Nodes = new[]
            {
                new EffectNodeSpec { Name = "gpu", Emitter = new EmitterSpec
                {
                    Name = "gpu", MaxParticles = 16, Duration = 1f, RateOverTime = 6f,
                    StartLifetimeMin = 1f, StartLifetimeMax = 1f,
                } },
            },
            TimelineEvents = new[] { new TimelineEventSpec(1f, "end", 0) },
        };
        var service = SceneAndLighting.VfxTestData.Service(asset);
        service.GpuEngineProvider = () => engine;
        using var handle = (Scene.EffectInstanceHandle)service.Play(new LumenPlayRequest { MapIndex = 111, EffectId = asset.EffectId });
        SceneAndLighting.VfxTestData.Step(service, 1f);
        Require(!handle.IsEmitting, "The effect ended on this frame.");
        engine.CaptureMainThread(Frame(1f));
        float budget = engine.CapturedFrame!.Emitters[0].Parameters.Slots.Z;
        Require(budget == 6f, $"The end pulse must spawn its 6 particles while the instance drains, got {budget}.");
        engine.CaptureMainThread(Frame(0.5f, 1));
        Require(engine.IsInstanceAlive(0), "The pulse's particles keep the drain alive for their lifetime.");
        engine.CaptureMainThread(Frame(0.5f, 2));
        Require(!engine.HasActiveWork, "The drain ends once the pulse's lifetime has passed.");
    }

    [LumenFact]
    public static void PausedCapturePreservesTheInitialBurstUntilTimeAdvances()
    {
        using var engine = new LumenGpuParticleEngine(16);
        engine.CreateInstance(new EmitterSpec
        {
            Name = "paused-initial-burst", MaxParticles = 16, Duration = 1f,
            Bursts = new[] { new ParticleBurstSpec(0f, 12) }, StartLifetimeMin = 1f, StartLifetimeMax = 1f,
        }, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), mapIndex: 7, realTime: false, emissionSeed: 1u);
        engine.CaptureMainThread(PausedFrame(0.016f));
        float pausedBudget = engine.CapturedFrame!.Emitters[0].Parameters.Slots.Z;
        engine.CaptureMainThread(Frame(0.016f, 1));
        float resumedBudget = engine.CapturedFrame!.Emitters[0].Parameters.Slots.Z;
        Require(pausedBudget == 0f && resumedBudget == 12f,
            $"Expected paused/resumed budgets 0/12, actual {pausedBudget}/{resumedBudget}.");
    }

    [LumenFact]
    public static void BurstStateIndicesAreCompactPerInstanceAndReusedAfterRelease()
    {
        using var engine = new LumenGpuParticleEngine(64);
        var spec = new EmitterSpec { Name = "state", MaxParticles = 16, RateOverTime = 0, StartLifetimeMin = 1, StartLifetimeMax = 1 };
        var transform = new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity);
        int a = engine.CreateInstance(spec, transform, -1, false, 1u);
        int b = engine.CreateInstance(spec, transform, -1, false, 2u);
        engine.CaptureMainThread(Frame(0.01f));
        uint slotA = StateSlot(engine, a), slotB = StateSlot(engine, b);
        Require(slotA == 0u && slotB == 1u, $"Expected compact state indices 0/1, actual {slotA}/{slotB}.");
        engine.DestroyInstance(a, immediate: true);
        engine.CaptureMainThread(Frame(0.01f, 1));
        int c = engine.CreateInstance(spec, transform, -1, false, 3u);
        engine.CaptureMainThread(Frame(0.01f, 2));
        Require(StateSlot(engine, c) == slotA && StateSlot(engine, b) == slotB,
            $"A released index is reused and live indices stay stable, actual c={StateSlot(engine, c)} b={StateSlot(engine, b)}.");
        Require(engine.CapturedFrame!.StateSlotCount == 2, "The state buffer is sized by peak concurrent instances.");
    }

    private static uint StateSlot(LumenGpuParticleEngine engine, int instanceId) =>
        Array.Find(engine.CapturedFrame!.Emitters, e => e.InstanceId == instanceId).Parameters.StateSlot;

    [LumenFact]
    public static void EmitterDrawsAreScopedToTheCapturingMap()
    {
        var onSeven = new ParticleEmitterFrame(1, default, Array.Empty<GpuCurveSample>(), null, LumenBlendMode.Additive, 7);
        var unscoped = new ParticleEmitterFrame(2, default, Array.Empty<GpuCurveSample>(), null, LumenBlendMode.Additive);
        Require(!onSeven.IsVisibleOnMap(9), "A map 7 instance must not draw while map 9 is captured.");
        Require(onSeven.IsVisibleOnMap(7), "A map 7 instance draws on its own map.");
        Require(onSeven.IsVisibleOnMap(-1), "An unscoped capture draws every map.");
        Require(unscoped.IsVisibleOnMap(9), "A map-less instance draws everywhere.");
    }

    [LumenFact]
    public static void RealTimeInstanceDrainsOnUnscaledTimeWhilePaused()
    {
        using var realTime = new LumenGpuParticleEngine(8);
        using var gameTime = new LumenGpuParticleEngine(8);
        EmitterSpec spec = new()
        {
            Name = "drain", MaxParticles = 8, Looping = true, Duration = 1,
            StartLifetimeMin = 0.5f, StartLifetimeMax = 0.5f,
        };
        int fast = realTime.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), 3, realTime: true, emissionSeed: 1u);
        int slow = gameTime.CreateInstance(spec, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), 3, realTime: false, emissionSeed: 1u);
        realTime.DestroyInstance(fast);
        gameTime.DestroyInstance(slow);
        realTime.CaptureMainThread(PausedFrame(1f));
        gameTime.CaptureMainThread(PausedFrame(1f));
        Require(!realTime.HasActiveWork, "A real-time instance drains on unscaled time while paused.");
        Require(gameTime.HasActiveWork, "A game-time instance must not advance through a paused frame.");
    }

    [LumenFact]
    public static void CameraBillboardBasisCancelsIsoRimSquashWithoutStrippingZoom()
    {
        const float squash = 0.003f;
        float pitch = 35.3f * MathF.PI / 180f;
        float yaw = 45f * MathF.PI / 180f;
        Vector3 forward = Vector3.Normalize(new Vector3(
            MathF.Cos(pitch) * MathF.Sin(yaw),
            -MathF.Sin(pitch),
            MathF.Cos(pitch) * MathF.Cos(yaw)));
        Vector3 camRight = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        Vector3 camUp = Vector3.Cross(forward, camRight);
        var isoView = new Matrix4x4(
            camRight.X, camRight.Y * squash, camRight.Z, 0f,
            camUp.X, camUp.Y * squash, camUp.Z, 0f,
            -forward.X, -forward.Y * squash, -forward.Z, 0f,
            0f, 0f, 0f, 1f);
        RimLumen.Core.Rendering.CameraBillboardBasis.Extract(isoView, out Vector3 right, out Vector3 up, out float yScale);
        Require(MathF.Abs(yScale - squash) < 1e-5f, $"Expected yScale={squash}, got {yScale}.");
        Vector3 viewRight = Vector3.TransformNormal(right, Matrix4x4.Transpose(isoView));
        Vector3 viewUp = Vector3.TransformNormal(up, Matrix4x4.Transpose(isoView));
        Require((viewRight - Vector3.UnitX).Length() < 1e-3f && (viewUp - Vector3.UnitY).Length() < 1e-3f,
            $"Expected camera XY axes in view space, got right={viewRight}, up={viewUp}.");

        RimLumen.Core.Rendering.CameraBillboardBasis.ComputeStretchedAxes(right, up, yScale, new Vector3(3f, 0f, 1f),
            out Vector3 sRight, out Vector3 sUp);
        Vector3 viewSRight = Vector3.TransformNormal(sRight, Matrix4x4.Transpose(isoView));
        Vector3 viewSUp = Vector3.TransformNormal(sUp, Matrix4x4.Transpose(isoView));
        Require(MathF.Abs(viewSRight.Length() - 1f) < 1e-3f && MathF.Abs(viewSUp.Length() - 1f) < 1e-3f
            && MathF.Abs(Vector3.Dot(viewSRight, viewSUp)) < 1e-3f,
            $"Stretched axes lost unit orthogonality in view space: right={viewSRight}, up={viewSUp}.");
    }

    [LumenFact]
    public static void UnrecordedClearsPersistAcrossSkippedFramesAndTrimReallocatedSlots()
    {
        using var engine = new LumenGpuParticleEngine(16);
        var identity = new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity);
        int first = engine.CreateInstance(Looping(), identity, -1, false, 1u);
        int second = engine.CreateInstance(Looping(), identity, -1, false, 2u);
        engine.CaptureMainThread(Frame(0.25f, 0));
        engine.MarkFrameEnqueued(0);
        engine.CompleteRecordedFrame(0);

        engine.DestroyInstance(first, immediate: true);
        engine.CaptureMainThread(Frame(0.25f, 1));
        Require(engine.CapturedFrame!.Clears is [var firstClear] && firstClear == new EmitterSlotRange(0, 8),
            "Frame 1 must capture the destroyed emitter's [0, 8) clear range.");
        Require(MathF.Abs(engine.CapturedFrame.Emitters[0].Parameters.State.X - 0.25f) < 1e-6f,
            "Frame 1 surviving emitter carries 0.25s integration dt.");

        // Frame 1 is not recorded (e.g. World-layer simulation frame); Frame 2 must carry both [0, 8) and accumulated dt.
        engine.CaptureMainThread(Frame(0.25f, 2));
        Require(engine.CapturedFrame!.Clears is [var retained] && retained == new EmitterSlotRange(0, 8),
            $"Unrecorded clear [0, 8) was lost on the next capture (Clears.Length={engine.CapturedFrame.Clears.Length}).");
        Require(MathF.Abs(engine.CapturedFrame.Emitters[0].Parameters.State.X - 0.5f) < 1e-6f,
            $"Surviving emitter must accumulate unrecorded GPU dt to 0.5s; got {engine.CapturedFrame.Emitters[0].Parameters.State.X}.");

        // Reusing [0, 3) before any frame records leaves only the unowned [3, 8) tail to clear.
        var small = new EmitterSpec { Name = "small", MaxParticles = 3, Looping = true, Duration = 1f, RateOverTime = 4f, StartLifetimeMin = 1f, StartLifetimeMax = 1f };
        int third = engine.CreateInstance(small, identity, -1, false, 3u);
        engine.DestroyInstance(second, immediate: true);
        engine.CaptureMainThread(Frame(0.25f, 3));
        Require(engine.CapturedFrame!.Clears is [var mergedTail] && mergedTail == new EmitterSlotRange(3, 13),
            $"Expected trimmed+coalesced clear [3, 16) (Offset=3, Capacity=13); got count={engine.CapturedFrame.Clears.Length}.");
        Require(engine.CapturedFrame.Emitters[0].InstanceId == third
            && MathF.Abs(engine.CapturedFrame.Emitters[0].Parameters.State.X - 0.25f) < 1e-6f,
            "Newly created emitter starts with its own 0.25s integration dt.");

        // An in-flight enqueued frame owns its clears and dt without duplicating them, restores both if retired unrecorded,
        // and consumes both permanently once recorded.
        engine.MarkFrameEnqueued(3);
        engine.CaptureMainThread(Frame(0.125f, 4));
        Require(engine.CapturedFrame!.Clears.Length == 0
            && MathF.Abs(engine.CapturedFrame.Emitters[0].Parameters.State.X - 0.125f) < 1e-6f,
            "In-flight enqueued clears and dt must not duplicate onto the next capture.");

        engine.RestoreDroppedFrame(3);
        engine.CaptureMainThread(Frame(0.125f, 5));
        Require(engine.CapturedFrame!.Clears is [var restored] && restored == new EmitterSlotRange(3, 13)
            && MathF.Abs(engine.CapturedFrame.Emitters[0].Parameters.State.X - 0.5f) < 1e-6f,
            $"Retiring an unrecorded queued frame must restore clears and 0.25s dt (expected 0.5s, got {engine.CapturedFrame.Emitters[0].Parameters.State.X}).");

        engine.MarkFrameEnqueued(5);
        engine.CompleteRecordedFrame(5);
        engine.CaptureMainThread(Frame(0.125f, 6));
        Require(engine.CapturedFrame!.Clears.Length == 0
            && MathF.Abs(engine.CapturedFrame.Emitters[0].Parameters.State.X - 0.125f) < 1e-6f,
            "Recorded clears and dt must be consumed once and not replayed.");
    }

    [LumenFact]
    public static void UnrenderedMapCaptureAdvancesLifecycleAndRetainsStateWithoutStagingSnapshot()
    {
        using var engine = new LumenGpuParticleEngine(16);
        var identity = new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity);
        var drainingSpec = new EmitterSpec
        {
            Name = "draining", MaxParticles = 8, Looping = true, Duration = 1f,
            RateOverTime = 8f, StartLifetimeMin = 0.5f, StartLifetimeMax = 0.5f,
        };
        int first = engine.CreateInstance(drainingSpec, identity, 7, false, 1u);
        int second = engine.CreateInstance(Looping(), identity, 7, false, 2u);
        engine.CaptureMainThread(Frame(0.25f, 0));
        engine.MarkFrameEnqueued(0);
        engine.CompleteRecordedFrame(0);

        engine.DestroyInstance(first, immediate: false);
        engine.EmitBurst(second, 5);
        engine.CaptureMainThread(PausedFrame(0.016f) with { FrameIndex = 1, RendersMap = false });
        Require(engine.CapturedFrame is null, "Paused RendersMap=false must not stage a ParticleFrame snapshot.");

        engine.CaptureMainThread(Frame(0.25f, 2) with { RendersMap = false });
        Require(engine.CapturedFrame is null, "RendersMap=false must not stage a ParticleFrame snapshot.");
        Require(engine.IsInstanceAlive(first), "Draining emitter survives before its 0.5s lifetime elapses.");

        engine.CaptureMainThread(Frame(0.25f, 3) with { RendersMap = false });
        Require(engine.CapturedFrame is null && !engine.IsInstanceAlive(first),
            "Draining emitter must finish draining across RendersMap=false captures without staging.");

        engine.CaptureMainThread(Frame(0.25f, 4));
        ParticleFrame resumed = engine.CapturedFrame!;
        Require(resumed.Clears is [var clear] && clear == new EmitterSlotRange(0, 8),
            "Next rendered capture must carry the clear from the emitter that drained while RendersMap=false.");
        Require(resumed.Emitters is [var live] && live.InstanceId == second
            && live.Parameters.Slots.Z == 8f
            && MathF.Abs(live.Parameters.State.X - 0.75f) < 1e-6f
            && MathF.Abs(live.Parameters.WorldPhysics.X - 1.0f) < 1e-6f,
            $"Surviving emitter must retain live burst/rate births capped at 8, advance NodeTime to 1.0s and accumulate 0.75s GPU dt; got budget={resumed.Emitters[0].Parameters.Slots.Z}, dt={resumed.Emitters[0].Parameters.State.X}, age={resumed.Emitters[0].Parameters.WorldPhysics.X}.");
    }

    private static LumenCaptureContext PausedFrame(float unscaled) => new()
    {
        FrameIndex = 0, DeltaTime = 0f, UnscaledDeltaTime = unscaled, ViewportWidth = 64, ViewportHeight = 64,
        ViewMatrix = Matrix4x4.Identity, ProjectionMatrix = Matrix4x4.Identity, LumenRenderPassId = 0,
    };

    private static EmitterSpec Looping() => new()
    {
        Name = "loop", MaxParticles = 8, Looping = true, Duration = 1,
        RateOverTime = 8, StartLifetimeMin = 1, StartLifetimeMax = 1
    };

    private static LumenCaptureContext Frame(float dt, ulong index = 0) => new()
    {
        FrameIndex = index, DeltaTime = dt, ViewportWidth = 64, ViewportHeight = 64,
        ViewMatrix = Matrix4x4.Identity, ProjectionMatrix = Matrix4x4.Identity, LumenRenderPassId = 0
    };

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
