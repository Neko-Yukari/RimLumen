using System;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Waylith.Graphics.Meshes;

namespace RimLumen.Core.Assets;

// Waylith-dependent half of the SPI, kept out of the WebSim link (RimLumen.WebSim.Core.props).
public static partial class LumenMeshRegistry
{
    // Requires: main thread; filePath names a Wavefront .obj file.
    // Ensures: parses it with Waylith ObjMeshLoader.Parse (no CpuMeshCache file is written), so the geometry follows
    //          Waylith's own OBJ convention: X mirrored, triangle winding reversed, polygons triangulated, a face
    //          vertex without vt reads UV (0,0). Returns positions, TexCoord0.xy and indices only; nothing is registered.
    // Throws: InvalidDataException naming the file for unreadable OBJ data or a LumenMeshGeometry limit.
    public static LumenMeshGeometry LoadObj(string filePath)
    {
        using Mesh mesh = ObjMeshLoader.Parse(filePath);
        CpuMeshData data = mesh.CpuStorage;
        if (!data.Layout.TryGetAttribute(VertexAttributeSemantic.Position, out VertexAttribute position) ||
            !data.Layout.TryGetAttribute(VertexAttributeSemantic.TexCoord0, out VertexAttribute uv))
            throw new InvalidDataException($"Mesh OBJ '{filePath}': no vertices.");
        int stride = data.Layout.GetStreamStride(position.Stream);
        ReadOnlySpan<byte> vertices = data.GetVertexStream(position.Stream).AsSpan();
        var positions = new Vector3[data.VertexCount];
        var uvs = new Vector2[data.VertexCount];
        for (int i = 0; i < positions.Length; i++)
        {
            positions[i] = MemoryMarshal.Read<Vector3>(vertices[(i * stride + position.OffsetBytes)..]);
            uvs[i] = MemoryMarshal.Read<Vector2>(vertices[(i * stride + uv.OffsetBytes)..]);
        }
        var indices = new int[data.IndexCount];
        NativeByteBuffer indexBuffer = data.GetIndexBuffer();
        if (data.IndexFormat == MeshIndexFormat.UInt16)
        {
            ReadOnlySpan<ushort> source = indexBuffer.AsSpan<ushort>();
            for (int i = 0; i < indices.Length; i++) indices[i] = source[i];
        }
        else
            indexBuffer.AsSpan<int>()[..indices.Length].CopyTo(indices);
        try
        {
            return new LumenMeshGeometry(positions, uvs, indices);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"Mesh OBJ '{filePath}': {error.Message}", error);
        }
    }
}
