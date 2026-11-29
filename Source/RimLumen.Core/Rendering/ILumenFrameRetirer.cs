namespace RimLumen.Core.Rendering;

// Internal companion to ILumenFrameContributor: contributors that queue per-frame GPU work retire that work when
// the captured frame will never be recorded. Kept out of Contracts/ so the public contributor ABI stays unchanged.
internal interface ILumenFrameRetirer
{
    // Requires: any thread; the owner has already dropped the captured frame.
    // Ensures: retires the queued frame once; a second call for the same index is a no-op.
    void RetireFrame(ulong frameIndex);
}
