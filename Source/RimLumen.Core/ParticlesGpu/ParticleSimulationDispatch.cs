using System;

namespace RimLumen.Core.ParticlesGpu;

internal static class ParticleSimulationDispatch
{
    internal const int GroupWidth = 64;
    internal const int SingleGroupCapacity = 1024;

    internal static int BlockCount(int capacity) => (capacity - 1) / GroupWidth + 1;
    internal static long ScratchBytes(int capacity) => (long)BlockCount(capacity) * sizeof(uint);
    internal static bool UsesParallelScan(int capacity) => capacity > SingleGroupCapacity;

    internal static bool NeedsSimulationDispatch(in ParticleEmitterFrame emitterFrame) =>
        !(emitterFrame.Parameters.State.X == 0f && emitterFrame.Parameters.Slots.Z == 0f &&
          emitterFrame.Parameters.State.Z == 0f && !emitterFrame.KillBelowFloor &&
          emitterFrame.Parameters.Map.Y == 0f && emitterFrame.Parameters.ExplicitCount == 0u);

    internal static int CountSmallEmitterBatchRun(ReadOnlySpan<ParticleEmitterFrame> emitters, ReadOnlySpan<int> emitterToTrail, int startIndex)
    {
        ParticleEmitterFrame first = emitters[startIndex];
        bool killBelowFloor = first.KillBelowFloor;
        int end = startIndex + 1;
        while (end < emitters.Length)
        {
            ParticleEmitterFrame next = emitters[end];
            int capacity = (int)next.Parameters.Slots.Y;
            if (emitterToTrail[end] >= 0 || UsesParallelScan(capacity)
                || next.KillBelowFloor != killBelowFloor || !NeedsSimulationDispatch(in next))
                break;
            end++;
        }
        return end - startIndex;
    }
}
