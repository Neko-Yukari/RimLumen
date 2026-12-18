using System;

namespace RimLumen.Core.ParticlesGpu;

internal static class ParticleSimulationDispatch
{
    internal const int GroupWidth = 64;
    internal const int TileSize = 4 * GroupWidth;
    private const int SmallCapacity = 16 * GroupWidth;

    internal static int BlockCount(int capacity) => (capacity - 1) / GroupWidth + 1;
    internal static long ScratchBytes(int capacity) => (long)BlockCount(capacity) * sizeof(uint);
    private static int Tiles(int capacity) => capacity <= SmallCapacity ? 1 : (capacity - 1) / TileSize + 1;

    internal static bool NeedsSimulationDispatch(in ParticleEmitterFrame emitterFrame) =>
        !(emitterFrame.Parameters.State.X == 0f && emitterFrame.Parameters.Slots.Z == 0f &&
          emitterFrame.Parameters.State.Z == 0f && !emitterFrame.KillBelowFloor &&
          emitterFrame.Parameters.Map.Y == 0f && emitterFrame.Parameters.ExplicitCount == 0u);

    // Small emitters (capacity <= 1024, Tiles == 1) always stay on single-group phase 0 regardless of
    // heterogeneous capacities; large emitters batch across gl_WorkGroupID.y only when their 256-slot tile grids match.
    internal static (int Rows, int Tiles, bool MaySpawn) Batch(ReadOnlySpan<ParticleEmitterFrame> emitters, ReadOnlySpan<int> emitterToTrail, int startIndex)
    {
        ref readonly ParticleEmitterFrame first = ref emitters[startIndex];
        int firstCapacity = (int)first.Parameters.Slots.Y;
        int tiles = Tiles(firstCapacity);
        bool small = tiles == 1;
        bool maySpawn = first.Parameters.Slots.Z != 0f || first.Parameters.ExplicitCount != 0u;
        int end = startIndex + 1;
        while (end < emitters.Length)
        {
            ref readonly ParticleEmitterFrame next = ref emitters[end];
            int nextTiles = Tiles((int)next.Parameters.Slots.Y);
            if (emitterToTrail[end] >= 0 || (small ? nextTiles != 1 : nextTiles != tiles)
                || next.KillBelowFloor != first.KillBelowFloor || !NeedsSimulationDispatch(in next))
                break;
            maySpawn |= next.Parameters.Slots.Z != 0f || next.Parameters.ExplicitCount != 0u;
            end++;
        }
        return (end - startIndex, tiles, maySpawn);
    }
}
