#version 450
#include "ParticleMaterial.glsl"
#include "ParticleProjection.glsl"

// Instanced mesh particles: one static mesh per registered geometry drawn once per live slot, shaded by
// ParticleBillboard.frag.glsl. The particle centre, size, colour and flipbook frame follow ParticleBillboard.vert.glsl;
// the axes mirror ParticleMeshMath.Basis (C#), selected by emitter.Mesh.x (LumenMeshAlignment).
layout(set = 0, binding = 0) uniform VertexUniforms { mat4 ViewProj; } camera;
layout(location = 0) in vec3 inPosition; // @vertex Position required
layout(location = 1) in vec2 inUv;       // @vertex TexCoord0 required

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUv;
layout(location = 2) out vec2 vRadialUv;
layout(location = 3) out vec2 vSoftAndGain;
layout(location = 4) out vec2 vDepthMask;

vec3 rotateByQuaternion(vec4 q, vec3 v)
{
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

// The Local billboard display rule for one world axis.
vec3 displayAxis(vec3 axis, bool vertical3D, bool topDown2D, float yScale, vec3 groundUp)
{
    if (vertical3D && topDown2D)
        return projectTopDownPitch(axis, groundUp);
    if (vertical3D)
        axis.y /= yScale;
    return axis;
}

void main()
{
    GpuEmitterParams emitter = emitters[uint(material._LumenDraw.x)];
    GpuParticle particle = particles[uint(emitter.Slots.x) + uint(gl_InstanceIndex)];
    vColor = vec4(0.0);
    vUv = inUv;
    // The disc centre: an untextured mesh draws solid, without the billboard's radial fade.
    vRadialUv = vec2(0.5);
    vSoftAndGain = vec2(emitter.State.y, emitter.Appearance.z * emitter.State.w);
    vDepthMask = vec2(0.0);
    if (particle.ActiveEmitter == 0u || particle.PositionAndAge.w >= particle.VelocityAndLifetime.w)
    {
        gl_Position = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }
    float normalizedAge = clamp(particle.PositionAndAge.w / particle.VelocityAndLifetime.w, 0.0, 1.0);
    float samplePosition = normalizedAge * 63.0;
    uint lower = uint(samplePosition);
    uint row = uint(emitter.Tables.x) * 64u;
    GpuCurveSample a = curves[row + lower];
    GpuCurveSample b = curves[row + min(lower + 1u, 63u)];
    float blend = fract(samplePosition);
    float size = particle.Size * mix(a.Size.x, b.Size.x, blend);
    vColor = particle.StartColor * mix(a.Color, b.Color, blend);
    if (emitter.SizeCone.w < 0.5) size *= emitter.Appearance.w;

    vec3 center = particle.PositionAndAge.xyz;
    vec3 velocity = particle.VelocityAndLifetime.xyz;
    if (emitter.SizeCone.w < 0.5)
    {
        center = (emitter.World * vec4(center, 1.0)).xyz;
        velocity = (emitter.World * vec4(velocity, 0.0)).xyz;
    }
    bool vertical3D = material._LumenVertical.x > 0.5;
    bool topDown2D = material._LumenVertical.y > 0.5;
    float yScale = material._LumenCameraUp.w > 0.0 ? material._LumenCameraUp.w : 1.0;
    vec3 groundUp = groundUpOf(material._LumenCameraUp.xyz);
    if (topDown2D)
    {
        if (vertical3D)
        {
            vec2 anchor = emitter.SizeCone.w > 0.5 ? lumenUnpackAnchor(particle.SpawnAnchorXZ) : lumenNodeGroundXZ(emitter.World);
            vec3 offset = projectTopDownPitch(center - vec3(anchor.x, LUMEN_GROUND_Y, anchor.y), groundUp);
            center = vec3(anchor.x + offset.x, material._LumenVertical.z, anchor.y + offset.z);
        }
        else
            center.y = material._LumenVertical.z;
    }
    else if (vertical3D)
        center.y /= yScale;

    vec3 cameraRight = material._LumenCameraRight.xyz;
    vec3 cameraUp = material._LumenCameraUp.xyz;
    vec3 x, y, z;
    uint alignment = uint(emitter.Mesh.x);
    if (alignment == 1u)
    {
        x = vec3(1.0, 0.0, 0.0);
        y = vec3(0.0, 0.0, 1.0);
        z = vec3(0.0, -1.0, 0.0);
    }
    else if (alignment == 0u)
    {
        x = cameraRight;
        y = cameraUp;
        z = normalize(cross(x, y));
    }
    else if (alignment == 2u)
    {
        x = cameraRight;
        y = cameraUp;
        if (!vertical3D)
        {
            vec3 rawRight = vec3(cameraRight.x, cameraRight.y * yScale, cameraRight.z);
            vec3 rawUp = vec3(cameraUp.x, cameraUp.y * yScale, cameraUp.z);
            vec3 horizontal = cross(vec3(0.0, 1.0, 0.0), cross(rawRight, rawUp));
            float horizontalLength = length(horizontal);
            x = horizontalLength > 1e-6 ? horizontal / horizontalLength : normalize(rawRight);
            y = vec3(0.0, 1.0, 0.0);
        }
        z = normalize(cross(x, y));
    }
    else
    {
        if (alignment == 3u)
        {
            x = rotateByQuaternion(emitter.WorldRotation, vec3(1.0, 0.0, 0.0));
            y = rotateByQuaternion(emitter.WorldRotation, vec3(0.0, 1.0, 0.0));
            z = rotateByQuaternion(emitter.WorldRotation, vec3(0.0, 0.0, 1.0));
        }
        else
        {
            // Velocity: +Z along the current world velocity, +Y as close to world up as possible.
            x = vec3(1.0, 0.0, 0.0);
            y = vec3(0.0, 1.0, 0.0);
            z = vec3(0.0, 0.0, 1.0);
            // Scaling by the largest component first keeps tiny nonzero speeds from underflowing.
            float largest = max(max(abs(velocity.x), abs(velocity.y)), abs(velocity.z));
            if (largest > 0.0)
            {
                z = normalize(velocity / largest);
                // side = cross(world up, z); only a velocity exactly along world up falls back to world +X.
                vec3 side = vec3(z.z, 0.0, -z.x);
                float sideLargest = max(abs(side.x), abs(side.z));
                x = sideLargest > 0.0 ? normalize(side / sideLargest) : vec3(1.0, 0.0, 0.0);
                y = cross(z, x);
            }
        }
        x = displayAxis(x, vertical3D, topDown2D, yScale, groundUp);
        y = displayAxis(y, vertical3D, topDown2D, yScale, groundUp);
        z = displayAxis(z, vertical3D, topDown2D, yScale, groundUp);
    }
    if (topDown2D)
    {
        // Every vertex shares the draw layer; the orthographic straight-down view keeps the XZ footprint.
        x.y = 0.0;
        y.y = 0.0;
        z.y = 0.0;
    }
    vec3 worldPosition = center + (x * inPosition.x + y * inPosition.y + z * inPosition.z) * size;
    gl_Position = camera.ViewProj * vec4(worldPosition, 1.0);
    if (topDown2D && emitter.ShapePosition.w > 0.5)
        vDepthMask = vec2(material._LumenVertical.w, worldPosition.z - emitter.ShapeScale.w);

    uint columns = uint(emitter.Flipbook.x);
    uint rows = uint(emitter.Flipbook.y);
    uint frameCount = columns * rows;
    uint frame = min(uint(fract(normalizedAge * emitter.Flipbook.z) * float(frameCount)), frameCount - 1u);
    vec2 tileOrigin = vec2(float(frame % columns) / float(columns), 1.0 - float(frame / columns + 1u) / float(rows));
    vUv = tileOrigin + inUv / vec2(float(columns), float(rows));
}
