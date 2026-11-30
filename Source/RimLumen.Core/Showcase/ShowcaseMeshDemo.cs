using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using RimLumen.Core.Assets;
using RimLumen.Core.Contracts;
using RimLumen.Core.Mod;
using RimLumen.Core.ParticlesGpu;
using RimLumen.Core.Scene;
using Verse;
using CurveKey = RimLumen.Core.Contracts.CurveKey;

namespace RimLumen.Core.Showcase;

// Mesh-particle demo around the map centre: L1 (orange, west) and L2 (cyan, east) shards in Horizontal (north row) and
// Vertical (south row) alignment, plus an L2 Velocity fountain (white, centre) whose shards turn with their arcs.
// The OBJ lives under Source/ and is read from the mod root, so it only exists in the repository-junction dev setup.
internal static class ShowcaseMeshDemo
{
    private const string MeshKey = "rimlumen.showcase.shard";
    private const string EffectId = "rimlumen.showcase.mesh_particles";
    private static readonly List<ILumenEffectHandle> handles = new();

    internal static bool Active => handles.Count != 0;

    // Requires: main thread; map is non-null.
    // Ensures: plays the demo when idle, otherwise stops it; throws FileNotFoundException naming the expected OBJ path.
    internal static void Toggle(Map map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (Active)
        {
            foreach (ILumenEffectHandle handle in handles) handle.Stop(allowFadeOut: false);
            handles.Clear();
            LumenSceneBootstrap.Catalog.Unregister(EffectId);
            Log.Message("[RimLumen] Mesh particle demo stopped.");
            return;
        }
        LumenSceneBootstrap.EnsureInitialized();
        RuntimeHelpers.RunClassConstructor(typeof(LumenGpuParticlesBootstrap).TypeHandle);
        string objPath = Path.Combine(LoadedModManager.GetMod<RimLumenMod>().Content.RootDir,
            "Source", "RimLumen.Core", "Showcase", "Meshes", "shard.obj");
        if (!File.Exists(objPath))
            throw new FileNotFoundException("[RimLumen] Mesh particle demo needs the repository OBJ (dev junction setup only).", objPath);
        LumenMeshRegistry.Register(MeshKey, LumenMeshRegistry.LoadObj(objPath));
        LumenSceneBootstrap.Catalog.Register(CreateAsset());
        handles.Add(LumenSceneBootstrap.Service.Play(new LumenPlayRequest
        {
            EffectId = EffectId,
            MapIndex = map.uniqueID,
            OriginWorld = new Vector3(map.Center.x + 0.5f, 0f, map.Center.z + 0.5f),
        }));
        Log.Message($"[RimLumen] Mesh particle demo playing at {map.Center} from {objPath}.");
    }

    private static EffectAsset CreateAsset() => new()
    {
        EffectId = EffectId,
        DefaultDuration = 4f,
        Nodes = new[]
        {
            Drift("l1_horizontal", LumenParticleTier.L1_NativeCpu, LumenMeshAlignment.Horizontal, new Vector3(-3f, 0f, 2.5f), new Vector4(1f, 0.45f, 0.08f, 1f)),
            Drift("l1_vertical", LumenParticleTier.L1_NativeCpu, LumenMeshAlignment.Vertical, new Vector3(-3f, 0f, -2.5f), new Vector4(1f, 0.45f, 0.08f, 1f)),
            Drift("l2_horizontal", LumenParticleTier.L2_GpuCompute, LumenMeshAlignment.Horizontal, new Vector3(3f, 0f, 2.5f), new Vector4(0.1f, 0.75f, 1f, 1f)),
            Drift("l2_vertical", LumenParticleTier.L2_GpuCompute, LumenMeshAlignment.Vertical, new Vector3(3f, 0f, -2.5f), new Vector4(0.1f, 0.75f, 1f, 1f)),
            new EffectNodeSpec
            {
                Name = "l2_velocity",
                // Pitch the cone axis (local +Y) onto screen-up +Z.
                LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f),
                Emitter = Emitter("l2_velocity", LumenParticleTier.L2_GpuCompute, LumenMeshAlignment.Velocity, Vector4.One,
                    LumenShapeKind.Cone, Vector3.Zero, startSpeed: (4f, 5.5f), maxParticles: 64, rate: 10f, worldSpace: true,
                    new[] { new ForceFieldSpec(ForceFieldKind.GravityDrag, new Vector3(0f, 0f, -1f), Vector3.Zero, 0f, 6f) }),
            },
        },
    };

    private static EffectNodeSpec Drift(string name, LumenParticleTier tier, LumenMeshAlignment alignment, Vector3 position, Vector4 color) => new()
    {
        Name = name,
        LocalPosition = position,
        Emitter = Emitter(name, tier, alignment, color, LumenShapeKind.CircleXZ, new Vector3(1.2f, 0f, 1.2f), startSpeed: (0.1f, 0.3f),
            maxParticles: 24, rate: 5f, worldSpace: false, Array.Empty<ForceFieldSpec>()),
    };

    private static EmitterSpec Emitter(string name, LumenParticleTier tier, LumenMeshAlignment alignment, Vector4 color,
        LumenShapeKind shape, Vector3 shapeExtents, (float Min, float Max) startSpeed, int maxParticles, float rate, bool worldSpace,
        ForceFieldSpec[] forceFields) => new()
    {
        Name = name,
        PreferredTier = tier,
        MaxParticles = maxParticles,
        Duration = 2f,
        Looping = true,
        RateOverTime = rate,
        WorldSpaceSimulation = worldSpace,
        Shape = shape,
        ShapeExtents = shapeExtents,
        ConeAngleDegrees = 35f,
        StartSpeedMin = startSpeed.Min,
        StartSpeedMax = startSpeed.Max,
        ForceFields = forceFields,
        StartLifetimeMin = 1.8f,
        StartLifetimeMax = 2.4f,
        StartSizeMin = 0.7f,
        StartSizeMax = 1.0f,
        StartColor = color,
        HdrIntensity = 1.6f,
        BillboardMode = LumenBillboardMode.Mesh,
        MeshKey = MeshKey,
        MeshAlignment = alignment,
        SizeOverLifetime = new ScalarCurve(new[] { new CurveKey(0f, 0.4f), new CurveKey(0.25f, 1f), new CurveKey(1f, 0.8f) }),
        ColorOverLifetime = new ColorGradient(new[]
        {
            new ColorStop(0f, new Vector4(1f, 1f, 1f, 0f)),
            new ColorStop(0.15f, new Vector4(1f, 1f, 1f, 1f)),
            new ColorStop(0.8f, new Vector4(1f, 1f, 1f, 1f)),
            new ColorStop(1f, new Vector4(1f, 1f, 1f, 0f)),
        }),
    };
}
