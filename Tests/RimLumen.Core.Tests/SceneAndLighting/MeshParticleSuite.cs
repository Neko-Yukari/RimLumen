using System;
using System.IO;
using System.Numerics;
using RimLumen.Core.Assets;
using RimLumen.Core.Contracts;
using RimLumen.Core.Rendering;
using RimLumen.Core.Scene;

namespace RimLumen.Core.Tests.SceneAndLighting;

[LumenTestSuite]
public static class MeshParticleSuite
{
    private static readonly LumenMeshGeometry Triangle = new(
        new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY }, new[] { 0, 1, 2 });

    [LumenFact]
    public static void VelocityBasisPointsZAlongVelocityWithYClosestToWorldUp()
    {
        Basis(new Vector3(0f, 0f, 5f), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, "velocity +Z");
        Basis(new Vector3(3f, 0f, 0f), -Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX, "velocity +X");
        Basis(new Vector3(0f, 4f, 0f), Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY, "velocity parallel to world up keeps X = world +X");
        Basis(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, "zero velocity keeps the world axes");
        ParticleMeshMath.VelocityBasis(new Vector3(1f, 2f, 3f), out Vector3 x, out Vector3 y, out Vector3 z);
        NativeTestData.Check(MathF.Abs(x.Y) < 1e-6f && y.Y > 0f && Near(Vector3.Cross(x, y), z) && Near(z, Vector3.Normalize(new Vector3(1f, 2f, 3f)))
            && MathF.Abs(x.Length() - 1f) < 1e-5f && MathF.Abs(y.Length() - 1f) < 1e-5f,
            $"Oblique velocity: right-handed orthonormal basis with horizontal X; x={x}, y={y}, z={z}.");
    }

    [LumenFact]
    public static void VelocityBasisFollowsTinyNonzeroVelocities()
    {
        Basis(new Vector3(5e-7f, 0f, 0f), -Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX, "velocity 5e-7 along +X");
        ParticleMeshMath.VelocityBasis(new Vector3(0f, 1f, -5e-7f), out Vector3 x, out Vector3 y, out _);
        NativeTestData.Check(Near(x, -Vector3.UnitX) && y.Z > 0.99f && y.Y > 0f,
            $"Near-vertical velocity tilted toward -Z keeps +Y toward world up: x={x}, y={y}.");
    }

    [LumenFact]
    public static void L1MeshBudgetSkipsOnlyTheEmittersThatDoNotFit()
    {
        long vertices = 0, indices = 0;
        bool[] admitted =
        {
            L1MeshBudget.TryAdmit(ref vertices, ref indices, L1MeshBudget.Vertices - 10, 100),
            L1MeshBudget.TryAdmit(ref vertices, ref indices, 11, 1),
            L1MeshBudget.TryAdmit(ref vertices, ref indices, 10, L1MeshBudget.Indices - 100),
            L1MeshBudget.TryAdmit(ref vertices, ref indices, 0, 1),
        };
        NativeTestData.Check(admitted[0] && !admitted[1] && admitted[2] && !admitted[3]
            && vertices == L1MeshBudget.Vertices && indices == L1MeshBudget.Indices,
            $"Admitted {string.Join(",", admitted)}; totals {vertices} / {indices} against {L1MeshBudget.Vertices} / {L1MeshBudget.Indices}.");
    }

    [LumenFact]
    public static void L1MeshBudgetWarningHasATenSecondCooldown()
    {
        long? last = null;
        bool[] warned =
        {
            L1MeshBudget.ShouldWarn(ref last, 1_000), L1MeshBudget.ShouldWarn(ref last, 5_000),
            L1MeshBudget.ShouldWarn(ref last, 10_999), L1MeshBudget.ShouldWarn(ref last, 11_000), L1MeshBudget.ShouldWarn(ref last, 12_000),
        };
        NativeTestData.Check(warned[0] && !warned[1] && !warned[2] && warned[3] && !warned[4] && last == 11_000,
            $"Warnings at 1s/5s/10.999s/11s/12s: {string.Join(",", warned)}; last={last}.");
    }

    [LumenFact]
    public static void EveryAlignmentFlattensOntoTheMoteLayerUnderTheStraightDown2DCamera()
    {
        Vector3 groundUp = Vector3.UnitZ;
        foreach (LumenMeshAlignment alignment in Enum.GetValues<LumenMeshAlignment>())
        foreach (bool vertical3D in new[] { false, true })
        {
            ParticleMeshMath.Basis(alignment, Vector3.UnitX, Vector3.UnitZ, 1f, vertical3D, isTopDown2D: true, groundUp,
                Quaternion.CreateFromYawPitchRoll(0.3f, 0.4f, 0.5f), new Vector3(1f, 2f, 3f), out Vector3 x, out Vector3 y, out Vector3 z);
            NativeTestData.Check(x.Y == 0f && y.Y == 0f && z.Y == 0f, $"{alignment} (vertical3D={vertical3D}) keeps a Y component: {x}, {y}, {z}.");
        }
        ParticleMeshMath.Basis(LumenMeshAlignment.Horizontal, Vector3.UnitX, Vector3.UnitY, 1f, false, false, groundUp,
            Quaternion.Identity, Vector3.Zero, out Vector3 hx, out Vector3 hy, out Vector3 hz);
        NativeTestData.Check(hx == Vector3.UnitX && hy == Vector3.UnitZ && hz == -Vector3.UnitY,
            $"Horizontal is the Horizontal billboard basis: {hx}, {hy}, {hz}.");
    }

    [LumenFact]
    public static void L1MeshEmittersWriteTheirGeometryPerParticleAndSurviveAnImmediateRelease()
    {
        LumenMeshRegistry.Register("mesh-suite.triangle", Triangle);
        var simulator = new CpuParticleSimulator();
        var origin = new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity);
        var quadSpec = new EmitterSpec { Name = "quad", MaxParticles = 4, StartLifetimeMin = 10f, StartLifetimeMax = 10f };
        var meshSpec = new EmitterSpec
        {
            Name = "mesh", MaxParticles = 4, StartLifetimeMin = 10f, StartLifetimeMax = 10f, StartSizeMin = 2f, StartSizeMax = 2f,
            BillboardMode = LumenBillboardMode.Mesh, MeshKey = "mesh-suite.triangle", TextureKey = "mesh-suite/texture",
        };
        int quad = simulator.AcquireEmitter(quadSpec, origin, 1u, false);
        int mesh = simulator.AcquireEmitter(meshSpec, origin, 2u, false);
        simulator.EmitBurst(quad, 2);
        simulator.EmitBurst(mesh, 2);
        Step(simulator);
        NativeTestData.Check(simulator.Vertices.Length == 2 * 4 + 2 * 3 && simulator.Indices.Length == 2 * 6 + 2 * 3
            && simulator.SubBatches.Count == 2 && simulator.SubBatches[0].IndexCount == 12 && simulator.SubBatches[1].IndexCount == 6,
            $"Quads and meshes keep their own strides: vertices={simulator.Vertices.Length}, indices={simulator.Indices.Length}, batches={simulator.SubBatches.Count}.");
        L1SubBatch meshBatch = simulator.SubBatches[1];
        for (int particle = 0; particle < 2; particle++)
        {
            ReadOnlySpan<uint> triangle = simulator.Indices.Slice(meshBatch.IndexStart + particle * 3, 3);
            ParticleVertex v0 = simulator.Vertices[(int)triangle[0]], v1 = simulator.Vertices[(int)triangle[1]], v2 = simulator.Vertices[(int)triangle[2]];
            NativeTestData.Check(Near(v1.Position - v0.Position, new Vector3(2f, 0f, 0f)) && Near(v2.Position - v0.Position, new Vector3(0f, 0f, 2f)),
                $"Horizontal mesh particle {particle}: mesh X -> +X and Y -> +Z at the particle size; {v0.Position}, {v1.Position}, {v2.Position}.");
            NativeTestData.Check(v0.RadialUv == new Vector2(0.5f) && v1.Uv == Vector2.UnitX && v2.Uv == Vector2.UnitY,
                $"Mesh UVs map into the single flipbook tile and the radial attribute sits at the disc centre; {v1.Uv}, {v2.Uv}, {v0.RadialUv}.");
        }

        simulator = new CpuParticleSimulator();
        quad = simulator.AcquireEmitter(quadSpec, origin, 1u, false);
        mesh = simulator.AcquireEmitter(meshSpec, origin, 2u, false);
        simulator.EmitBurst(quad, 2);
        simulator.EmitBurst(mesh, 2);
        StepOffThread(simulator);
        StepOffThread(simulator);
        simulator.ReleaseEmitter(quad, immediate: true);
        StepOffThread(simulator);
        NativeTestData.Check(simulator.SubBatches.Count == 1 && simulator.SubBatches[0].IndexStart == 0 && simulator.SubBatches[0].IndexCount == 6
            && simulator.Indices.Length == 6 && simulator.LiveParticleCount == 2,
            $"Dropping the released quads compacts the mesh batch by its own stride: batches={simulator.SubBatches.Count}, indices={simulator.Indices.Length}.");
        foreach (uint index in simulator.Indices)
            NativeTestData.Check(index < simulator.Vertices.Length, $"Compacted index {index} lies outside {simulator.Vertices.Length} vertices.");
        simulator.CompleteOffThread();
    }

    [LumenFact]
    public static void L1VerticalMeshUsesTheVerticalBillboardAxes()
    {
        LumenMeshRegistry.Register("mesh-suite.vertical", Triangle);
        var simulator = new CpuParticleSimulator();
        int mesh = simulator.AcquireEmitter(new EmitterSpec
        {
            Name = "vertical", MaxParticles = 1, StartLifetimeMin = 10f, StartLifetimeMax = 10f, StartSizeMin = 2f, StartSizeMax = 2f,
            BillboardMode = LumenBillboardMode.Mesh, MeshKey = "mesh-suite.vertical", MeshAlignment = LumenMeshAlignment.Vertical,
        }, new LumenEmitterTransform(Matrix4x4.Identity, Quaternion.Identity), 1u, false);
        simulator.EmitBurst(mesh, 1);
        Step(simulator);
        // Identity view: camera right +X, up +Y, so the Vertical axes are X -> +X, Y -> world up.
        ReadOnlySpan<ParticleVertex> v = simulator.Vertices;
        NativeTestData.Check(v.Length == 3 && simulator.Indices.Length == 3
            && Near(v[1].Position - v[0].Position, new Vector3(2f, 0f, 0f)) && Near(v[2].Position - v[0].Position, new Vector3(0f, 2f, 0f)),
            $"Vertical mesh particle: {v.Length} vertices, {simulator.Indices.Length} indices; {(v.Length == 3 ? $"{v[0].Position}, {v[1].Position}, {v[2].Position}" : "")}.");
    }

    [LumenFact]
    public static void GeometryOverTheSizeLimitsIsRejectedWithAReduceFacesHint()
    {
        var positions = new Vector3[LumenMeshGeometry.MaxVertices + 1];
        RejectGeometry(() => new LumenMeshGeometry(positions, new Vector2[positions.Length], new[] { 0, 1, 2 }), "1025 vertices");
        RejectGeometry(() => new LumenMeshGeometry(new Vector3[3], new Vector2[3], new int[LumenMeshGeometry.MaxIndices + 3]), "4099 indices");
    }

    private static void RejectGeometry(Func<LumenMeshGeometry> create, string count)
    {
        try
        {
            create();
        }
        catch (InvalidDataException error)
        {
            NativeTestData.Check(error.Message.Contains(count, StringComparison.Ordinal) && error.Message.Contains("reduce the face count", StringComparison.Ordinal),
                $"Expected '{count}' and the reduce-faces hint, got: {error.Message}");
            return;
        }
        throw new InvalidOperationException($"Expected rejection of {count}.");
    }

    [LumenFact]
    public static void ObjLoaderFollowsWaylithsMirroredTriangulatedConvention()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rimlumen-mesh-suite-{Environment.ProcessId}.obj");
        File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 0\nvt 1 1\nvt 0 1\nf 1/1 2/2 3/3 4/4\n");
        try
        {
            LumenMeshGeometry geometry = LumenMeshRegistry.LoadObj(path);
            NativeTestData.Check(geometry.VertexCount == 4 && geometry.IndexCount == 6,
                $"A quad face triangulates to 4 vertices and 6 indices, got {geometry.VertexCount}/{geometry.IndexCount}.");
            bool mirrored = false;
            for (int i = 0; i < geometry.VertexCount; i++)
                mirrored |= geometry.Positions[i] == new Vector3(-1f, 1f, 0f) && geometry.Uvs[i] == Vector2.One;
            NativeTestData.Check(mirrored, "Waylith ObjMeshLoader mirrors X and keeps each vertex's vt.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Basis(Vector3 velocity, Vector3 expectedX, Vector3 expectedY, Vector3 expectedZ, string label)
    {
        ParticleMeshMath.VelocityBasis(velocity, out Vector3 x, out Vector3 y, out Vector3 z);
        NativeTestData.Check(Near(x, expectedX) && Near(y, expectedY) && Near(z, expectedZ), $"{label}: x={x}, y={y}, z={z}.");
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-8f;

    private static void Step(CpuParticleSimulator simulator)
        => simulator.CaptureMainThread(Context());

    private static void StepOffThread(CpuParticleSimulator simulator)
        => simulator.CaptureOffThread(Context());

    private static LumenCaptureContext Context() => new()
    {
        FrameIndex = 1, DeltaTime = 0.05f, ViewportWidth = 100, ViewportHeight = 100,
        ViewMatrix = Matrix4x4.Identity, ProjectionMatrix = Matrix4x4.Identity, LumenRenderPassId = 0,
    };
}
