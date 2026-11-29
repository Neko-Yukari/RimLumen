using System;
using System.Collections.Generic;
using RimLumen.Core.Lighting;
using RimLumen.Core.Scene;
using RimLumen.Core.Compat;
using System.Linq;
using System.Numerics;
using RimLumen.Core.Contracts;
using RimLumen.Core.Rendering.Logic;
using UnityStubs.Rendering;
using Verse;
using Waylith;
using Waylith.Rendering;

namespace RimLumen.Core.Rendering;

internal sealed class RimLumenPipeline : IDisposable
{
    internal readonly EngineApplication App;
    internal readonly RimLumenPreBackbufferFeature Pre;
    internal readonly HdrTargets Targets;
    // Mirrors the current submission slot's R32_SFLOAT depth snapshot so particle materials can sample it.
    internal readonly BorrowedRenderTexture DepthProxy = new();
    internal readonly LightPoolShadows PoolShadows = new();
    internal ShaderPackRuntime ShaderPack { get; private set; }
    internal bool HasShaderPackRuntime => !disposed && ShaderPack is not null;
    internal bool IsDisposed => disposed;
    internal PipelineFrame? Captured;
    internal L1ParticleBatchRenderer L1Renderer { get; private set; } = null!;
    internal LightPoolRenderer LightPool { get; private set; } = null!;
    internal LightingTakeover Takeover { get; private set; } = null!;
    private bool renderMapFrame;
    private bool takeoverFrame;
    // Set when BeginCapture queued this frame's contributor work; cleared when the frame is handed to the host or retired.
    private bool enqueuedForCapture;
    private Map? lastMap;
    private ulong captureIndex;
    private float gameSeconds;
    private float gameDeltaSeconds;
    private float realDeltaSeconds;
    private CameraView view;
    private Vector4 depthParams;
    private int mapIndex = -1;
    private LumenColorBlendSpace colorBlendSpace;
    private ILumenFrameContributor[] contributors = Array.Empty<ILumenFrameContributor>();
    private ILumenFrameContributor[] activeContributors = Array.Empty<ILumenFrameContributor>();
    private readonly List<ILumenFrameContributor> activeContributorBuffer = new();
    // Main-thread scratch ownership for appenders; moved into a rented MeshDrawFrame only when non-empty.
    private readonly List<FinalDrawItem> scratchDraws = new();
    private readonly List<FinalDrawItem> scratchShadows = new();
    internal readonly RimLumenMapChain MapChain;
    private bool disposed;

    internal RimLumenPipeline(EngineApplication app)
    {
        App = app;
        Targets = new HdrTargets(app);
        ShaderPack = new ShaderPackRuntime(app, RimLumenRenderHost.ActiveShaderPack);
        MapChain = new RimLumenMapChain(this);
        Pre = new RimLumenPreBackbufferFeature(this);
        RimLumenRenderHost.LatchFrameSettings();
        app.PrePollEvents += LatchFrameSettings;
        app.BeforeGraphicsShutdown += Shutdown;
        app.OnShutdown += Quiesce;
    }

    internal void ReplaceShaderPack(ShaderPackRuntime nextRuntime)
    {
        // Callers wait for the render thread and device first; the HDR framebuffers reference the previous
        // runtime's bloom layout, so retire them instead of accumulating stale VkFramebuffer objects.
        Targets.Dispose();
        // DepthProxy pointed at a slot of those targets; drop the pointer now instead of leaving a freed
        // GpuTextureAllocation reachable until the next HDR record rebinds it.
        DepthProxy.Clear();
        PoolShadows.LightSum.Clear();
        ShaderPackRuntime? old = ShaderPack;
        ShaderPack = nextRuntime;
        old?.Dispose();
    }

    internal void Attach()
    {
        LumenSceneBootstrap.EnsureInitialized();
        L1Renderer ??= new L1ParticleBatchRenderer(DepthProxy, App.RenderContext?.FramesInFlight ?? 3);
        LightPool ??= new LightPoolRenderer();
        Takeover ??= new LightingTakeover(LightPool, PoolShadows.LightSum);
        LumenSceneBootstrap.Simulator.HdrRendererAttached = true;
        string[] names = App.FrameRenderer.Features.Select(feature => feature.GetType().Name).ToArray();
        int index = FeatureOrderGuard.ComputePreBackbufferInsertIndex(names);
        if (index < 0) throw new InvalidOperationException("MapRenderFeature is unavailable.");
        App.FrameRenderer.InsertFeature(index, Pre);
    }

    internal void Detach()
    {
        CompleteL1Simulation();
        App.WaitForRenderThreadIdle();
        App.FrameRenderer.RemoveFeature(Pre);
    }

    // Ensures: main thread. No capture completes the job once the feature is gone, so finish it here and log its
    //          exception instead of letting WaylithJobRuntime discard it with the handle; cleanup continues. Callers run
    //          it before WaitForRenderThreadIdle, which rethrows a faulted render thread's exception.
    private static void CompleteL1Simulation()
    {
        try { LumenSceneBootstrap.Simulator.CompleteOffThread(); }
        catch (Exception ex) { Log.Error("[RimLumen] L1 simulation job failed: " + ex); }
    }

    // Ensures: any thread. Removal is queued for the main thread: the render thread must not edit the feature list, and Detach()
    //   would deadlock there on WaitForRenderThreadIdle. Frames already captured keep their own feature snapshot and no-op once tripped.
    internal void DetachAfterFailSafe() => App.FrameRenderer.RenderToMainThread.Enqueue(() =>
    {
        CompleteL1Simulation();
        App.FrameRenderer.RemoveFeature(Pre);
        // The render thread may already be faulted and would never answer WaitForRenderThreadIdle; the CPU
        // light-field state must still be dropped, so release without waiting for it.
        try { MapLightFieldCollector.Release(App, waitIdle: false); }
        catch (Exception ex) { Log.Error($"[RimLumen] MapLightField release after fail-safe failed: {ex}"); }
    });

    // Ensures: any thread; only the call that actually trips the fail-safe logs.
    internal void TripRenderFailSafe(Exception ex)
    {
        if (!RimLumenRenderHost.TripFailSafe()) return;
        // Logged from the main thread: this can run on the render thread.
        string message = $"[RimLumen] Render pipeline fail-safe tripped; detaching RimLumen features: {ex}";
        App.FrameRenderer.RenderToMainThread.Enqueue(() => Log.Error(message));
    }

    // The current map unless it is torn down. Leaving a game (GenScene.GoToMainMenu, loading a save) first disposes every
    // map (Game.Dispose sets Map.Disposed) and then runs MemoryUtility.ClearAllMapsAndWorld as an asynchronous long
    // event, which nulls each map's reference fields (glowGrid included) and clears Game.maps while currentMapIndex
    // still points into it, so Find.CurrentMap itself can throw. That clear runs only while ShouldWaitForEvent holds and
    // only after the map read last here was disposed; such waiting frames skip the read. Other waiting frames still
    // capture (simDt 0, real time runs), with the current map read fresh.
    private Map? SimulatableMap()
    {
        if (Current.ProgramState != ProgramState.Playing) return lastMap = null;
        if (LongEventHandler.ShouldWaitForEvent && lastMap is { Disposed: true }) return null;
        lastMap = Find.CurrentMap;
        return lastMap is { Disposed: false } ? lastMap : null;
    }

    // Matches Waylith MapRenderFeature.CaptureFrame (:263) so map draws and GPU staging run iff the host renders the map.
    private static bool IsMapRendered() =>
        !RimWorldWaylith.LongEventState.EventWithoutStandardWindowRunning
        && RimWorld.Planet.WorldRendererUtility.DrawingMap
        && MapGenerator.mapBeingGenerated == null;

    internal static bool IsMapRenderedNow() =>
        Current.ProgramState == ProgramState.Playing
        && !LongEventHandler.ShouldWaitForEvent
        && Current.Game != null
        && Current.CameraDriver?.MyCamera != null
        && Find.CurrentMap is { Disposed: false }
        && IsMapRendered();

    internal void BeginCapture(in FrameTiming timing)
    {
        // FrameRenderer.BeginMainThreadFrame:220-230 runs all early hooks before CaptureFrame:186-192.
        // This is before ComputeRenderFeature drains Enqueue.
        captureIndex = (ulong)timing.FrameNumber;
        renderMapFrame = false;
        takeoverFrame = false;
        enqueuedForCapture = false;
        colorBlendSpace = RimLumenRenderHost.CurrentFrameColorBlendSpace;
        mapIndex = -1;
        contributors = Array.Empty<ILumenFrameContributor>();
        var camera = Current.CameraDriver?.MyCamera;
        Map? map = SimulatableMap();
        if (Current.Game == null || map == null || camera == null)
        {
            LumenSceneBootstrap.Simulator.CompleteOffThread();
            MapLightFieldCollector.BeginCapture(App, null);
            return;
        }
        MapLightFieldCollector.BeginCapture(App, map);
        bool renderMap = renderMapFrame = IsMapRendered();
        takeoverFrame = renderMap && LightingTakeover.EvaluateFrame();
        // TickManagerUpdate counts completed ticks; its time budget may run fewer than the requested speed.
        TickManager tickManager = Current.Game.tickManager;
        float unscaledDt = MathF.Max(0f, timing.DeltaTime);
        // Root_Play skips Game.UpdatePlay while waiting; TicksThisFrame then still belongs to the previous update.
        float simDt = LongEventHandler.ShouldWaitForEvent ? 0f : tickManager.TicksThisFrame / 60f;
        gameSeconds = tickManager.TicksGame / 60f;
        gameDeltaSeconds = simDt;
        realDeltaSeconds = unscaledDt;
        view = CameraViewFactory.GetView(camera);
        depthParams = new Vector4(camera.nearClipPlane, camera.farClipPlane, camera.orthographic ? 1f : 0f, 1f);
        var extent = App.RenderContext!.Extent;
        int currentMapIndex = map.uniqueID;
        mapIndex = currentMapIndex;
        var capture = new LumenCaptureContext
        {
            CurrentMapIndex = currentMapIndex,
            ColorBlendSpace = colorBlendSpace,
            FrameIndex = captureIndex, DeltaTime = simDt, UnscaledDeltaTime = unscaledDt,
            ViewportWidth = extent.Width, ViewportHeight = extent.Height,
            ViewMatrix = view.View, ProjectionMatrix = view.Projection,
            LumenRenderPassId = RimLumenRenderHost.LumenRenderPassId,
            RendersMap = renderMap
        };
        var compute = new LumenComputeContext { FrameIndex = captureIndex, DeltaTime = simDt, UnscaledDeltaTime = unscaledDt };
        activeContributorBuffer.Clear();
        foreach (ILumenFrameContributor contributor in LumenHostRegistry.GetSharedContributorsSnapshot())
        {
            // The service can activate a later contributor in this very capture.
            if (!contributor.HasActiveWork) continue;
            // L1 simulates on a Waylith worker; this frame stages the simulation scheduled by the previous one.
            if (ReferenceEquals(contributor, LumenSceneBootstrap.Simulator)) LumenSceneBootstrap.Simulator.CaptureOffThread(in capture);
            else contributor.CaptureMainThread(in capture);
            if (!renderMap) continue;
            activeContributorBuffer.Add(contributor);
            contributor.EnqueuePreCompute(in compute);
            if (ReferenceEquals(contributor, LumenSceneBootstrap.Simulator))
            {
                Matrix4x4 proj = view.Projection;
                L1Renderer.Stage(captureIndex, LumenSceneBootstrap.Simulator.Vertices, LumenSceneBootstrap.Simulator.Indices,
                    LumenSceneBootstrap.Simulator.SubBatches, depthParams,
                    new Vector4(proj.M33, proj.M34, proj.M43, proj.M44));
            }
            if (ReferenceEquals(contributor, LumenSceneBootstrap.Service))
                LightPool.Stage(captureIndex, LumenSceneBootstrap.Service.Lights);
        }
        if (!renderMap) return;
        enqueuedForCapture = true;
        if (takeoverFrame) LightPool.StageVanilla(captureIndex, map);
        LightPool.Prepare(captureIndex, map, takeoverFrame, RimLumenRenderHost.ObjectShadows);
        bool changed = activeContributorBuffer.Count != activeContributors.Length;
        for (int i = 0; !changed && i < activeContributors.Length; i++)
            changed = !ReferenceEquals(activeContributorBuffer[i], activeContributors[i]);
        // Captured frames may still be on the render thread; publish replacements, never mutate their arrays.
        if (changed) activeContributors = activeContributorBuffer.ToArray();
        contributors = activeContributors;
    }

    internal PipelineFrame? Capture(in FrameTiming timing)
    {
        Captured = null;
        if (!renderMapFrame || SimulatableMap() == null || !IsMapRendered() || Current.CameraDriver?.MyCamera == null)
        {
            RetireEnqueuedFrame();
            RestorePendingAdapterCommandsIfMapActive();
            return null;
        }
        MeshDrawSubmissionSnapshot snapshot = MeshDrawSubmission.CaptureFlushedSnapshot(App.GraphicsDevice!);
        MeshDrawFrame? mesh = null, glowMesh = null, lightMesh = null, shadowMesh = null, distortionMesh = null;
        try
        {
            Captured = CaptureFrame(in timing, snapshot, ref mesh, ref glowMesh, ref lightMesh, ref shadowMesh, ref distortionMesh);
            // The host's RenderFrame owns a captured frame from here on.
            if (Captured is not null) enqueuedForCapture = false;
            return Captured;
        }
        finally
        {
            if (Captured is null)
            {
                RetireEnqueuedFrame();
                RestoreAllAdapterCommands(in snapshot);
                mesh?.Dispose();
                glowMesh?.Dispose();
                lightMesh?.Dispose();
                shadowMesh?.Dispose();
                distortionMesh?.Dispose();
            }
        }
    }

    // Ensures: any thread on the main-thread capture path; retires this capture's queued contributor work exactly once.
    internal void RetireEnqueuedFrame()
    {
        if (!enqueuedForCapture) return;
        enqueuedForCapture = false;
        foreach (ILumenFrameContributor contributor in contributors)
            if (contributor is ILumenFrameRetirer retirer)
                retirer.RetireFrame(captureIndex);
    }

    internal void RestorePendingAdapterCommandsIfMapActive()
    {
        if (LumenHostRegistry.DrawAdapters.Count == 0 || App.GraphicsDevice is null || !IsMapRendered())
            return;
        MeshDrawSubmissionSnapshot snapshot = MeshDrawSubmission.CaptureFlushedSnapshot(App.GraphicsDevice);
        RestoreAllAdapterCommands(in snapshot);
    }

    internal static void RestoreAllAdapterCommands(in MeshDrawSubmissionSnapshot snapshot)
    {
        if (LumenHostRegistry.DrawAdapters.Count == 0) return;
        MeshDrawCommand[] commands = snapshot.Commands;
        for (int i = 0; i < snapshot.CommandCount; i++)
        {
            MeshDrawCommand command = commands[i];
            if (LumenHostRegistry.DrawAdapters.ContainsKey(command.PassId))
                commands[i] = WithPassId(in command, LayerPassRouter.Resolve(command.Layer));
        }
    }

    private static MeshDrawCommand WithPassId(in MeshDrawCommand command, byte passId) =>
        new(command.Mesh, command.Material, command.PropertyRange, command.Matrix, command.SubmeshIndex,
            passId, command.Instancing, command.RenderQueueOverride, command.Layer, command.Storage);

    private PipelineFrame? CaptureFrame(in FrameTiming timing, MeshDrawSubmissionSnapshot snapshot,
        ref MeshDrawFrame? mesh, ref MeshDrawFrame? glowMesh, ref MeshDrawFrame? lightMesh, ref MeshDrawFrame? shadowMesh,
        ref MeshDrawFrame? distortionMesh)
    {
        try
        {
            DrawItemFactory maker = MeshDrawSubmission.DrawItemMaker ?? throw new InvalidOperationException("DrawItemFactory is unavailable.");
            int excludedGlowLayers = 0;
            Matrix4x4 viewMatrix = view.View;
            foreach (DrawAdapterPass pass in LumenHostRegistry.DrawAdapters.Values)
            {
                excludedGlowLayers |= pass.Adapter.ExcludedGlowLayerMask;
                pass.Prepare(snapshot.Commands, snapshot.CommandCount, in viewMatrix);
            }
        for (int i = 0; i < snapshot.CommandCount; i++)
        {
            MeshDrawCommand command = snapshot.Commands[i];
            if (command.PassId == RimLumenRenderHost.DistortionPassId)
            {
                FinalDrawItem? offset = maker.TryMake(in command, snapshot.PropertyArena, UnityEngine.Shader.GlobalKeywordKey, i);
                if (offset is null) continue;
                if (offset.RenderQueue == int.MaxValue) FinalDrawItem.Return(offset);
                else
                {
                    distortionMesh ??= new MeshDrawFrame(timing.FrameNumber, view, MeshDrawFrame.RentList(), MeshDrawFrame.RentList(), Vector3.UnitY);
                    distortionMesh.Draws.Add(offset);
                }
                continue;
            }
            if (LumenHostRegistry.DrawAdapters.TryGetValue(command.PassId, out DrawAdapterPass? route))
            {
                FinalDrawItem? candidate = RimLumenRenderHost.CanRouteAdapterDrawsNow
                    ? maker.TryMake(in command, snapshot.PropertyArena, UnityEngine.Shader.GlobalKeywordKey, i, null, route.Order(i))
                    : null;
                if (candidate != null)
                {
                    try
                    {
                        MaterialBinding? binding = candidate.RenderQueue == int.MaxValue ? null
                            : route.Adapter.AdaptBinding(candidate, colorBlendSpace);
                        if (binding != null)
                        {
                            if (binding.PipelineState.Depth.Write)
                                throw new InvalidOperationException("RimLumen routed materials must not write shared scene depth.");
                            mesh ??= NewFrame(in timing);
                            mesh.Draws.Add(LightPoolShadows.CopyWithBinding(candidate, binding, RimLumenRenderHost.LumenRenderPassId,
                                in candidate.Uniforms, in candidate.Resources));
                            continue;
                        }
                    }
                    finally { FinalDrawItem.Return(candidate); }
                }
                snapshot.Commands[i] = WithPassId(in command, LayerPassRouter.Resolve(command.Layer));
                continue;
            }
            bool vanillaGlow = command.PassId != RimLumenRenderHost.LumenRenderPassId;
            if (vanillaGlow)
            {
                if (!RimLumenRenderHost.VanillaAdditiveBloomActive
                    || (command.PassId != 0 && command.PassId != RimWorldWaylith.Rendering.RenderPassIds.MapMain)
                    || ((uint)command.Layer < 32u && (excludedGlowLayers & (1 << command.Layer)) != 0))
                    continue;
                try
                {
                    FinalDrawItem? candidate = maker.TryMake(in command, snapshot.PropertyArena, UnityEngine.Shader.GlobalKeywordKey, i);
                    if (candidate == null) continue;
                    bool keep = candidate.RenderQueue < int.MaxValue &&
                        AdditiveEmissiveFilter.IsAdditiveEmissive(candidate.Binding.PipelineState, candidate.Binding.Shader.Key);
                    if (keep)
                    {
                        ShaderDef? def = DefDatabase<ShaderDef>.GetNamedSilentFail(candidate.Binding.Shader.Key);
                        if (def?.GetModExtension<LumenEmissiveModExtension>() is { EnableHdrBloom: false }) keep = false;
                    }
                    FinalDrawItem.Return(candidate);
                    if (!keep) continue;
                }
                catch (Exception ex)
                {
                    // Native RimLumen effects keep rendering; only the third-party/vanilla glow enhancement is dropped.
                    Log.Error($"[RimLumen] Vanilla additive compatibility fail-safe tripped; disabling vanilla glow enhancement: {ex}");
                    RimLumenRenderHost.TripVanillaAdditiveFuse();
                    // Drop the copies this frame already took too, so the tripping frame shows no enhancement either.
                    if (glowMesh is not null)
                    {
                        foreach (FinalDrawItem copy in glowMesh.Draws) FinalDrawItem.Return(copy);
                        glowMesh.Draws.Clear();
                    }
                    continue;
                }
                // Preserve the original MapMain submission; only this fresh glow copy changes pass.
                command = WithPassId(in command, RimLumenRenderHost.LumenRenderPassId);
            }
            FinalDrawItem? draw = maker.TryMake(in command, snapshot.PropertyArena, UnityEngine.Shader.GlobalKeywordKey, i);
            if (draw == null) continue;
            if (draw.RenderQueue == int.MaxValue)
            {
                FinalDrawItem.Return(draw);
                continue;
            }
            if (draw.Binding.PipelineState.Depth.Write)
            {
                FinalDrawItem.Return(draw);
                throw new InvalidOperationException("RimLumen routed materials must not write shared scene depth.");
            }
            if (vanillaGlow)
            {
                glowMesh ??= NewFrame(in timing);
                glowMesh.Draws.Add(draw);
            }
            else
            {
                mesh ??= NewFrame(in timing);
                mesh.Draws.Add(draw);
            }
        }
        int unsupported = 0;
        foreach (PersistentDrawCallSource source in snapshot.PersistentSources)
        {
            IReadOnlyList<FinalDrawItem> items = source.DrawItemsReadOnly;
            for (int i = 0; i < items.Count; i++)
                if (items[i].PassId == RimLumenRenderHost.LumenRenderPassId) unsupported++;
        }
        if (unsupported > 0)
            Log.Error($"[RimLumen] Unsupported routed persistent draws: {unsupported}. Public-only copy is unavailable; submit dynamic MeshDrawCommand instead.");
        // Particles were staged on the main thread in BeginCapture and their mesh upload was just drained
        // by CaptureFlushedSnapshot, so they join this frame's sorted pass-0 list instead of recording
        // their own command-buffer work inside the HDR pass.
        try
        {
            L1Renderer.AppendDraws(scratchDraws, maker, snapshot.PropertyArena, mesh?.Draws.Count ?? 0,
                captureIndex, colorBlendSpace);
            MoveScratchDraws(ref mesh, in timing);
        }
        finally { ReturnScratchDraws(); }
        foreach (ILumenFrameContributor contributor in contributors)
            if (contributor is ILumenHdrDrawAppender appender)
            {
                try
                {
                    appender.AppendHdrDraws(captureIndex, scratchDraws, maker, snapshot.PropertyArena,
                        mesh?.Draws.Count ?? 0, DepthProxy);
                    MoveScratchDraws(ref mesh, in timing);
                }
                finally { ReturnScratchDraws(); }
            }
        int lightRounds;
        try
        {
            lightRounds = LightPool.AppendDraws(scratchDraws, scratchShadows, maker, snapshot.PropertyArena, captureIndex, takeoverFrame);
            MoveScratchDraws(ref lightMesh, in timing);
            if (scratchShadows.Count > 0)
            {
                shadowMesh ??= NewFrame(in timing);
                shadowMesh.Draws.AddRange(scratchShadows);
                scratchShadows.Clear();
            }
        }
        finally
        {
            ReturnScratchDraws();
            foreach (FinalDrawItem draw in scratchShadows) FinalDrawItem.Return(draw);
            scratchShadows.Clear();
        }

        ShaderPackSpec activePack = RimLumenRenderHost.ActiveShaderPack;
        bool runOnEmptyFrames = activePack.RunOnEmptyFrames;
        GlowGroupMask glowGroups = GlowGroupMask.None;
        int earlyGlowCount = 0;
        if (glowMesh is not null)
            foreach (FinalDrawItem glow in glowMesh.Draws)
            {
                GlowGroup group = GlowGroups.Classify(glow.RenderQueue);
                glowGroups |= GlowGroups.Mask(group);
                if (group == GlowGroup.Early) earlyGlowCount++;
            }
        int routedDrawCount = (mesh?.Draws.Count ?? 0) + earlyGlowCount;
        int distortionDrawCount = distortionMesh?.Draws.Count ?? 0;
        bool earlyWork = HdrFrameGate.Decide(contributors.Length > 0, routedDrawCount, distortionDrawCount, runOnEmptyFrames)
            != HdrFrameMode.Skip;
        bool lateWork = activePack.BloomMipLevels > 0 && (glowGroups & ~GlowGroupMask.Early) != 0;
        if (!earlyWork && !lateWork && !takeoverFrame)
        {
            RimLumenRenderHost.SetFrameCapabilities(false, false);
            return null;
        }
        bool hasDirectHdr = HasDirectHdrContributor(contributors);
        bool hasHdrDraws = HdrFrameGate.ShouldRenderHdr(routedDrawCount, hasDirectHdr);
        bool renderHdr = HdrFrameGate.ShouldRenderHdr(routedDrawCount, hasDirectHdr, runOnEmptyFrames, distortionDrawCount);
        if (!renderHdr) RimLumenRenderHost.SetFrameCapabilities(false, false);
        Map? map = Find.CurrentMap;
        int mapSizeX = map?.Size.x ?? 0;
        int mapSizeZ = map?.Size.z ?? 0;
        float skyGlow = map?.skyManager?.CurSkyGlow ?? 1f;
        float zoomRootSize = Current.CameraDriver?.ZoomRootSize ?? 24f;
        bool isPaused = Current.Game?.tickManager?.Paused ?? false;
        bool hasSceneDepth = activePack.RequiresSceneDepth || hasHdrDraws;
        bool hasMapLightField = RimLumenRenderHost.IsMapLightFieldActive && map is not null;
        var extent = App.RenderContext!.Extent;
        ShaderPackUniformBlockSnapshot rtParams = RimLumenRenderHost.ShaderPackParams.CaptureSnapshot();
        Matrix4x4 viewProjection = view.ViewProjection;
        ShaderPackUniforms uniforms = ShaderPackUniforms.Build(
            in viewProjection,
            (int)extent.Width,
            (int)extent.Height,
            mapSizeX,
            mapSizeZ,
            gameSeconds,
            (float)timing.ElapsedTime,
            gameDeltaSeconds,
            realDeltaSeconds,
            skyGlow,
            zoomRootSize,
            hasHdrDraws,
            hasSceneDepth,
            hasMapLightField,
            isPaused,
            colorBlendSpace == LumenColorBlendSpace.Linear,
            RimLumenRenderHost.CurrentFrameDistortionRefractsEffects,
            in rtParams);

        return new PipelineFrame(captureIndex, view, mesh, glowMesh, lightMesh, shadowMesh, lightRounds, distortionMesh, contributors, depthParams,
            mapIndex, renderHdr, hasHdrDraws, hasSceneDepth, activePack.BloomMipLevels, uniforms, glowGroups,
            earlyWork, colorBlendSpace, takeoverFrame);
        }
        finally
        {
            ReturnScratchDraws();
        }
    }

    private MeshDrawFrame NewFrame(in FrameTiming timing) => new(timing.FrameNumber, view,
        MeshDrawFrame.RentList(), MeshDrawFrame.RentList(), Vector3.UnitY);

    private void MoveScratchDraws(ref MeshDrawFrame? frame, in FrameTiming timing)
    {
        if (scratchDraws.Count == 0) return;
        frame ??= NewFrame(in timing);
        frame.Draws.AddRange(scratchDraws);
        scratchDraws.Clear();
    }

    private void ReturnScratchDraws()
    {
        foreach (FinalDrawItem draw in scratchDraws) FinalDrawItem.Return(draw);
        scratchDraws.Clear();
    }

    internal static bool HasDirectHdrContributor(IEnumerable<ILumenFrameContributor> frameContributors)
        => frameContributors.Any(contributor => contributor.RequiresDirectHdrPass);

    internal void Recorded() => RimLumenRenderHost.SetFrameCapabilities(true, true);

    private void Quiesce()
    {
        // EngineApplication.Dispose:866 runs other features before BeforeGraphicsShutdown:868 inside
        // one catch-all. Retire our work earlier too, so another feature throwing cannot skip cleanup.
        CompleteL1Simulation();
        App.WaitForRenderThreadIdle();
        App.GraphicsDevice?.WaitIdleAndRun(() => { });
        Detach();
        Dispose();
    }

    private static void LatchFrameSettings(EngineApplication _) => RimLumenRenderHost.LatchFrameSettings();

    private void Shutdown(EngineApplication _) => Dispose();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        App.PrePollEvents -= LatchFrameSettings;
        App.BeforeGraphicsShutdown -= Shutdown;
        App.OnShutdown -= Quiesce;
        CompleteL1Simulation();
        LumenSceneBootstrap.Simulator.HdrRendererAttached = false;
        Release("L1Particles", L1Renderer.Dispose);
        Release("LightPool", LightPool.Dispose);
        Release("MapLightField", () => MapLightFieldCollector.DisposeGpu(App));
        Release("DepthProxy", DepthProxy.Dispose);
        Release("LightPoolShadows", PoolShadows.LightSum.Dispose);
        // Destroy framebuffers/textures before the render passes and their pipelines.
        Release("HdrTargets", Targets.Dispose);
        Release("ShaderPackRuntime", () => ShaderPack.Dispose());
        Release("MapChain", MapChain.Dispose);
        Log.Message("[RimLumen] Vulkan resource shutdown completed.");
    }

    private static void Release(string name, Action release)
    {
        try { release(); }
        catch (Exception ex) { Log.Error("[RimLumen] Vulkan resource shutdown failed: " + name + ": " + ex); }
    }
}

internal sealed class PipelineFrame(
    ulong index,
    CameraView view,
    MeshDrawFrame? mesh,
    MeshDrawFrame? glowMesh,
    MeshDrawFrame? lightMesh,
    MeshDrawFrame? shadowMesh,
    int lightRounds,
    MeshDrawFrame? distortionMesh,
    ILumenFrameContributor[] contributors,
    Vector4 depthParams,
    int mapIndex,
    bool renderHdr,
    bool hasHdrDraws,
    bool hasSceneDepth,
    int bloomMipLevels,
    ShaderPackUniforms uniforms,
    GlowGroupMask glowGroups,
    bool earlyWork,
    LumenColorBlendSpace colorBlendSpace,
    bool takeover) : IDisposable
{
    internal bool Takeover { get; } = takeover;
    internal LumenColorBlendSpace ColorBlendSpace { get; } = colorBlendSpace;
    internal CameraView View { get; } = view;
    internal bool RenderHdr { get; } = renderHdr;
    internal bool HasHdrDraws { get; } = hasHdrDraws;
    internal bool HasSceneDepth { get; } = hasSceneDepth;
    internal int BloomMipLevels { get; } = bloomMipLevels;
    internal ShaderPackUniforms Uniforms { get; set; } = uniforms;
    internal int MapIndex { get; } = mapIndex;
    internal ulong Index { get; } = index;
    internal MeshDrawFrame? Mesh { get; } = mesh;
    internal MeshDrawFrame? GlowMesh { get; } = glowMesh;
    internal MeshDrawFrame? LightMesh { get; } = lightMesh;
    internal bool HasLightPools => LightMesh is not null;
    // Object-shadow casters (LightPoolRenderer.AppendDraws), round r at queue LightPoolRenderer.RenderQueue + r; null
    // without any.
    internal MeshDrawFrame? ShadowMesh { get; } = shadowMesh;
    internal int LightRounds { get; } = lightRounds;
    internal MeshDrawFrame? DistortionMesh { get; } = distortionMesh;
    internal bool HasGlowDraws => (GlowGroupsCaptured & GlowGroupMask.Early) != 0;
    internal GlowGroupMask GlowGroupsCaptured { get; } = glowGroups;
    internal bool ShouldSplit(GlowGroup group) => GlowGroups.ShouldSplit(group, GlowGroupsCaptured, earlyWork, BloomMipLevels);
    internal ILumenFrameContributor[] Contributors { get; } = contributors;
    internal Vector4 DepthParams { get; } = depthParams;

    public void Dispose()
    {
        // Contributors that queued GPU work for this frame retire it here; a recorded frame is already consumed.
        foreach (ILumenFrameContributor contributor in Contributors)
            if (contributor is ILumenFrameRetirer retirer)
                retirer.RetireFrame(Index);
        Mesh?.Dispose();
        GlowMesh?.Dispose();
        LightMesh?.Dispose();
        ShadowMesh?.Dispose();
        DistortionMesh?.Dispose();
    }
}
