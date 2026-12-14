using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using GameWorld.Core.Components;
using GameWorld.Core.Components.Rendering;
using GameWorld.Core.Rendering;
using GameWorld.Core.SceneNodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Shared.Core.ErrorHandling;

namespace AssetEditorMCP;

internal sealed partial class EditorTools
{
    private static PreviewOptions PreviewSettings(Request request)
    {
        var p = request.Preview ?? throw new ArgumentException("Missing preview options.");
        if (p.Size is < 128 or > 768 || !float.IsFinite(p.Yaw) || !float.IsFinite(p.Pitch) || MathF.Abs(p.Pitch) > 89)
            throw new ArgumentException("Use size 128-768, finite yaw and pitch between -89 and 89 degrees.");
        if (p.MultiView && (p.Size < 256 || p.Size % 2 != 0))
            throw new ArgumentException("Use an even total size from 256 to 768 for multiView.");
        return p;
    }

    private Reply Preview(Request request)
    {
        var tab = Tab(request.TabId);
        var scene = Kitbash(tab) ?? throw new ArgumentException("Expected a Kitbash tab.");
        var p = PreviewSettings(request);
        var main = scene.GetNodeByName<MainEditableNode>(SpecialNodes.EditableModel);
        var level = p.Lod == null ? null : main?.GetLodNodes().SingleOrDefault(l => l.LodValue == p.Lod)
            ?? throw new ArgumentException("Choose an existing editable LOD.");
        var visible = scene.GetEnumeratorConditional(_ => true).OfType<Rmv2MeshNode>()
            .Where(m => Ancestors(m).All(n => n.IsVisible || n == level) &&
                (level != null ? Ancestors(m).Contains(level) : p.IncludeReferences || Ancestors(m).Contains(main))).ToArray();
        if (visible.Length == 0)
            throw new InvalidOperationException("No visible Kitbash meshes.");
        return RenderPreview(request, scopes.GetRequiredService<IServiceProvider>(tab), p, visible);
    }

    private Reply RenderPreview(Request request, IServiceProvider services, PreviewOptions p,
        Rmv2MeshNode[] visible, object? composition = null)
    {
        var baseline = Baseline(request, p);
        if (p.MultiView && visible.Sum(m => (long)m.Geometry.VertexCount()) > 1_000_000)
            throw new InvalidOperationException("Use a single view or choose a smaller LOD for more than 1000000 visible vertices.");
        var bounds = WorldBounds(visible);
        var center = baseline?.Center ?? Vector(p.Center, (bounds.Min + bounds.Max) * 0.5f, "center");
        var distance = baseline?.Distance ?? p.Distance ?? Math.Max(0.1f, Vector3.Distance(bounds.Min, bounds.Max) * 1.4f);
        if (!float.IsFinite(distance) || distance <= 0.01f || distance >= 25000 || !float.IsFinite(center.LengthSquared()))
            throw new ArgumentException("Use a finite center and a distance within the camera's clipping range.");
        int tile = p.MultiView ? p.Size / 2 : p.Size;
        var pixels = new byte[p.Size * p.Size * 4];
        var views = new object[p.MultiView ? 4 : 1];
        byte[] png = [];
        for (var i = 0; i < views.Length; i++)
        {
            var x = (i % 2) * tile;
            var y = (i / 2) * tile;
            var yaw = p.Yaw % 360 + i * 90;
            var camera = p with { Size = tile, Yaw = yaw };
            png = DrawPreview(services, visible, camera, center, distance, out var framing);
            CopyTile(png, pixels, p.Size, x, y, tile);
            views[i] = new { x, y, size = tile, yaw, p.Pitch, framing, difference = CompareTile(baseline, pixels, x, y, tile) };
        }
        if (p.MultiView)
            png = EncodeSheet(p.Size, pixels);
        var previewId = RememberFrame(request, p, center, distance, pixels);
        var data = new { request.TabId, width = p.Size, height = p.Size, mimeType = "image/png",
            previewId, p.MultiView, p.CompareTo, views,
            p.Yaw, p.Pitch, p.Lod, includeReferences = p.Lod == null && p.IncludeReferences, center = Values(center), distance, composition,
            visibleMeshes = visible.Length, triangles = visible.Sum(m => (long)m.Geometry.GetIndexCount() / 3),
            bytes = png.Length, sha256 = Convert.ToHexString(SHA256.HashData(png)) };
        return new Reply(JsonSerializer.SerializeToElement(data, Protocol.Json), Png: png);
    }

    // A separate queue and camera keep this call independent of the last viewport frame and pending AE photo exports.
    private static byte[] DrawPreview(IServiceProvider services, Rmv2MeshNode[] meshes, PreviewOptions p,
        Vector3 center, float distance, out object framing)
    {
        var resolver = services.GetRequiredService<IDeviceResolver>();
        var device = resolver.Device;
        var targets = device.GetRenderTargets();
        var viewport = device.Viewport;
        var scissor = device.ScissorRectangle;
        var blend = device.BlendState;
        var depth = device.DepthStencilState;
        var raster = device.RasterizerState;
        var sampler = device.SamplerStates[0];
        using var target = new RenderTarget2D(device, p.Size, p.Size, false, SurfaceFormat.Color, DepthFormat.Depth24,
            0, RenderTargetUsage.PreserveContents);
        try
        {
            device.SetRenderTarget(target);
            using var camera = new ArcBallCamera(resolver);
            // The standard orbit clamps pitch near the poles. Use AE's full orbit for high-angle views.
            if (!camera.TryApplyNavigationState(new(center, MathHelper.ToRadians(p.Yaw % 360),
                -MathHelper.ToRadians(p.Pitch), distance, 1, ProjectionType.Perspective, UseOrbitUp: true)))
                throw new ArgumentException("Invalid preview camera.");
            using var resources = new GraphicsResourceCreator(() => device, services.GetRequiredService<IScopedLogger>());
            using var engine = ActivatorUtilities.CreateInstance<RenderEngineComponent>(services, camera, resources);
            engine.Initialize();
            var time = new GameTime();
            engine.Update(time);
            foreach (var mesh in meshes)
            {
                var parent = Matrix.Identity;
                foreach (var ancestor in Ancestors(mesh).Skip(1).Where(n => n.Parent != null).Reverse())
                    parent *= ancestor.ModelMatrix;
                mesh.Render(engine, parent);
            }
            engine.Draw(time);
            framing = Framing(camera, meshes);
            device.SetRenderTarget(null);
            using var stream = new MemoryStream();
            target.SaveAsPng(stream, p.Size, p.Size);
            if (stream.Length > 1_500_000)
                throw new InvalidOperationException("PNG too large for the local transport. Reduce size.");
            return stream.ToArray();
        }
        finally
        {
            device.SetRenderTargets(targets);
            device.Viewport = viewport;
            device.ScissorRectangle = scissor;
            device.BlendState = blend;
            device.DepthStencilState = depth;
            device.RasterizerState = raster;
            device.SamplerStates[0] = sampler;
        }
    }
}
