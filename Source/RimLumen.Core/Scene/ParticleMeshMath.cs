using System;
using System.Numerics;
using RimLumen.Core.Contracts;
using RimLumen.Core.Rendering;

namespace RimLumen.Core.Scene;

// Mesh-mode particle orientation, mirrored by ParticleMesh.vert.glsl.
internal static class ParticleMeshMath
{
    // Requires: compensated display camera axes from CameraBillboardBasis.Extract, its positive Y scale ratio, a unit
    //           world rotation and the particle's world-space velocity (before the display rule).
    // Ensures: display-space axes for mesh X/Y/Z, so a vertex v draws at center + (x*v.X + y*v.Y + z*v.Z) * size.
    //          Horizontal is the Horizontal billboard basis (X -> +X, Y -> +Z, Z -> -Y). Camera and Vertical reuse their
    //          billboard axes with Z = normalize(right x up). Local and Velocity are world bases that take the Local
    //          billboard display rule. Velocity points +Z along the velocity with +Y as close to world up as possible
    //          (velocity parallel to up keeps X = world +X) and keeps the world axes at zero velocity. Under the
    //          straight-down 2D camera every axis is flattened onto the draw layer.
    internal static void Basis(LumenMeshAlignment alignment, in Vector3 cameraRight, in Vector3 cameraUp,
        float yScaleRatio, bool isVertical3D, bool isTopDown2D, in Vector3 groundUp, in Quaternion worldRotation,
        in Vector3 worldVelocity, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        switch (alignment)
        {
            case LumenMeshAlignment.Horizontal:
                x = Vector3.UnitX;
                y = Vector3.UnitZ;
                z = -Vector3.UnitY;
                break;
            case LumenMeshAlignment.Camera:
                x = cameraRight;
                y = cameraUp;
                z = Vector3.Normalize(Vector3.Cross(x, y));
                break;
            case LumenMeshAlignment.Vertical:
                ParticleBillboardMath.Vertical(cameraRight, cameraUp, yScaleRatio, isVertical3D, out x, out y);
                z = Vector3.Normalize(Vector3.Cross(x, y));
                break;
            case LumenMeshAlignment.Local:
                x = Display(Vector3.Transform(Vector3.UnitX, worldRotation), isVertical3D, isTopDown2D, yScaleRatio, groundUp);
                y = Display(Vector3.Transform(Vector3.UnitY, worldRotation), isVertical3D, isTopDown2D, yScaleRatio, groundUp);
                z = Display(Vector3.Transform(Vector3.UnitZ, worldRotation), isVertical3D, isTopDown2D, yScaleRatio, groundUp);
                break;
            default:
                VelocityBasis(worldVelocity, out x, out y, out z);
                x = Display(x, isVertical3D, isTopDown2D, yScaleRatio, groundUp);
                y = Display(y, isVertical3D, isTopDown2D, yScaleRatio, groundUp);
                z = Display(z, isVertical3D, isTopDown2D, yScaleRatio, groundUp);
                break;
        }
        if (isTopDown2D)
        {
            x.Y = 0f;
            y.Y = 0f;
            z.Y = 0f;
        }
    }

    internal static void VelocityBasis(in Vector3 velocity, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        // Scaling by the largest component first keeps tiny nonzero speeds from underflowing.
        float largest = MathF.Max(MathF.Max(MathF.Abs(velocity.X), MathF.Abs(velocity.Y)), MathF.Abs(velocity.Z));
        if (!(largest > 0f))
        {
            x = Vector3.UnitX;
            y = Vector3.UnitY;
            z = Vector3.UnitZ;
            return;
        }
        z = Vector3.Normalize(velocity / largest);
        // side = cross(world up, z); only a velocity exactly along world up falls back to world +X.
        var side = new Vector3(z.Z, 0f, -z.X);
        float sideLargest = MathF.Max(MathF.Abs(side.X), MathF.Abs(side.Z));
        x = sideLargest > 0f ? Vector3.Normalize(side / sideLargest) : Vector3.UnitX;
        y = Vector3.Cross(z, x);
    }

    // The Local billboard display rule (ParticleBillboardMath.Local) for one world axis.
    private static Vector3 Display(Vector3 axis, bool isVertical3D, bool isTopDown2D, float yScaleRatio, in Vector3 groundUp)
    {
        if (isVertical3D && isTopDown2D) return CameraBillboardBasis.ProjectTopDownPitch(axis, groundUp);
        if (isVertical3D) axis.Y /= yScaleRatio;
        return axis;
    }
}
