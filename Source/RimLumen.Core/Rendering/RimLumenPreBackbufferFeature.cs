using System;
using System.Collections.Generic;
using Waylith.Graphics;
using Waylith.Rendering;

namespace RimLumen.Core.Rendering;

internal sealed class RimLumenPreBackbufferFeature(RimLumenPipeline owner) : IRenderFeature, IEarlyMainThreadRenderFeature
{
    public bool IsActive => owner.Captured != null;
    public IReadOnlyList<IRenderPass> Passes { get; } = Array.Empty<IRenderPass>();

    public void BeginMainThreadFrame(in FrameTiming timing)
    {
        if (RimLumenRenderHost.FailSafeTripped) return;
        try { owner.BeginCapture(in timing); }
        catch (Exception ex) { owner.TripRenderFailSafe(ex); }
    }

    // Runs on the render thread when the dequeued frame still names us, before its recording; there is no frame number
    // and replays skip it. RimLumen frame state is finalized on the main thread during capture, so nothing to do here.
    public void OnRenderThreadFrameDequeued()
    {
    }

    public object? CaptureFrame(in FrameTiming timing)
    {
        if (!RimLumenRenderHost.FailSafeTripped)
        {
            try { return owner.Capture(in timing); }
            catch (Exception ex) { owner.TripRenderFailSafe(ex); }
        }
        // BeginCapture may already have queued this frame's GPU work; without Capture it would never be recorded.
        owner.RetireEnqueuedFrame();
        owner.RestorePendingAdapterCommandsIfMapActive();
        owner.Captured = null;
        return null;
    }

    public void OnRenderTargetRebuilt(IRenderTarget target) => owner.MapChain.OnRenderTargetRebuilt(target);
}
