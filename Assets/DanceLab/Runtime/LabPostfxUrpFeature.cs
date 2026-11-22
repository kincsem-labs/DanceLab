using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// urp runs post-fx as a renderer feature, not through OnRenderImage, so the
// lab chain lives in a feature pass that hands the LabPostfxFeature its ping-
// pong targets and lets the component drive the stage blits.
public sealed class LabPostfxUrpFeature : ScriptableRendererFeature
{
    private sealed class ChainPass : ScriptableRenderPass
    {
        private LabPostfxFeature target;
        private RTHandle tmpA, tmpB;

        public ChainPass()
        {
            renderPassEvent = RenderPassEvent.AfterRendering;
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            if (target == null) target = LabPostfxFeature.instance;
            if (target == null || LabPostfxFeature.Off || target.doc == null) return;

            var color = renderingData.cameraData.renderer.cameraColorTargetHandle;
            var desc = renderingData.cameraData.cameraTargetDescriptor;
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;

            tmpA = RTHandles.Alloc(desc, name: "_LabPostfxTmpA");
            tmpB = RTHandles.Alloc(desc, name: "_LabPostfxTmpB");

            Graphics.Blit(color.rt, tmpA.rt);
            target.RunChainUrp(tmpA.rt, tmpB.rt);
            // RunChainUrp always writes its final frame back to src (= tmpA),
            // so copy tmpA into the camera color target, not tmpB. tmpB is just
            // a ping-pong scratch target and may hold a stale intermediate.
            var cmd = CommandBufferPool.Get("LabPostfxCopyOut");
            cmd.Blit(tmpA.rt, color.rt);
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }

        public override void FrameCleanup(CommandBuffer cmd)
        {
            tmpA?.Release();
            tmpB?.Release();
            tmpA = null;
            tmpB = null;
        }
    }

    private ChainPass pass;

    public override void Create()
    {
        pass = new ChainPass();
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        renderer.EnqueuePass(pass);
    }
}
