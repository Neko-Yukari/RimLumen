using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Numerics;

namespace RimLumen.Core.Assets;

/// <summary>
/// Immutable triangle geometry for Mesh-mode particles: positions, UVs and indices only (no normals, no lighting).
/// The constructor copies and validates its input once; both particle tiers trust it afterwards.
/// </summary>
public sealed class LumenMeshGeometry
{
    public const int MaxVertices = 1024;
    public const int MaxIndices = 4096;
    // Per Mesh-mode emitter, checked at the asset boundary: maxParticles × VertexCount and maxParticles × IndexCount.
    public const int MaxEmitterVertices = 65_536;
    public const int MaxEmitterIndices = 262_144;

    private readonly Vector3[] positions;
    private readonly Vector2[] uvs;
    private readonly int[] indices;

    // Requires: positions and uvs of equal length in [3, MaxVertices], finite; indices a triangle list
    //           (count a multiple of 3, in [3, MaxIndices]) referencing existing vertices.
    // Ensures: owns private copies; throws InvalidDataException naming the violated limit otherwise.
    public LumenMeshGeometry(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Vector2> uvs, ReadOnlySpan<int> indices)
    {
        if (positions.Length != uvs.Length)
            throw new InvalidDataException($"Mesh geometry: {positions.Length} positions but {uvs.Length} UVs; every vertex needs one UV.");
        if (positions.Length < 3 || positions.Length > MaxVertices)
            throw new InvalidDataException($"Mesh geometry: {positions.Length} vertices, must be in [3, {MaxVertices}]; reduce the face count first.");
        if (indices.Length < 3 || indices.Length > MaxIndices || indices.Length % 3 != 0)
            throw new InvalidDataException($"Mesh geometry: {indices.Length} indices, must be a triangle list in [3, {MaxIndices}]; reduce the face count first.");
        for (int i = 0; i < positions.Length; i++)
        {
            Vector3 p = positions[i];
            Vector2 uv = uvs[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z) || !float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
                throw new InvalidDataException($"Mesh geometry: vertex {i} position and UV must be finite.");
        }
        for (int i = 0; i < indices.Length; i++)
        {
            if ((uint)indices[i] >= (uint)positions.Length)
                throw new InvalidDataException($"Mesh geometry: index {i} = {indices[i]} is outside [0, {positions.Length}).");
        }
        this.positions = positions.ToArray();
        this.uvs = uvs.ToArray();
        this.indices = indices.ToArray();
    }

    // Mesh-local units; one unit spans the particle's full width.
    public ReadOnlySpan<Vector3> Positions => positions;
    // Per-vertex UV in [0,1] tile space (v = 1 is image top), remapped into the particle's flipbook frame.
    public ReadOnlySpan<Vector2> Uvs => uvs;
    // Triangle list into Positions/Uvs.
    public ReadOnlySpan<int> Indices => indices;
    public int VertexCount => positions.Length;
    public int IndexCount => indices.Length;
}

/// <summary>
/// Framework SPI: main-thread registry of named particle mesh geometry used by both L1 and L2. Registration is
/// explicit (no directory scanning) and must happen before the assets that reference a key are loaded, because
/// Mesh-mode emitters resolve their meshKey once at the asset boundary and reject unknown keys.
/// </summary>
public static partial class LumenMeshRegistry
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, LumenMeshGeometry> registered = new(StringComparer.Ordinal);

    // Requires: main thread; key is non-empty; geometry is non-null.
    // Ensures: associates key with geometry; overwrites any prior registration for key. Emitters already playing
    //          keep the geometry they resolved.
    public static void Register(string key, LumenMeshGeometry geometry)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(geometry);
        lock (Sync) registered[key] = geometry;
    }

    public static bool TryGetRegistered(string key, [NotNullWhen(true)] out LumenMeshGeometry? geometry)
    {
        lock (Sync) return registered.TryGetValue(key, out geometry);
    }

    // Requires: key passed the asset boundary (LumenAssetRules), so it is registered.
    internal static LumenMeshGeometry Resolve(string key)
    {
        lock (Sync) return registered[key];
    }
}
