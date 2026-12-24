"""Integration-only probe. Its host, pack and tab are created by HostTests."""
import asyncio
import base64
import hashlib
import json
import os
import subprocess
import sys
import tomllib

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client


async def main():
    exe, pack, tab = sys.argv[1:]
    config = subprocess.check_output([exe, "--config", "json"], encoding="utf-8")
    entry = json.loads(config)["mcpServers"]["asseteditor"]
    assert entry["command"] == exe and not entry["args"]
    toml = subprocess.check_output([exe, "--config", "codex"], encoding="utf-8")
    assert tomllib.loads(toml)["mcp_servers"]["asseteditor"]["command"] == exe
    params = StdioServerParameters(**entry, env={k: os.environ[k] for k in ("ASSETEDITOR_MCP_PID", "ASSETEDITOR_MCP_CLIENT_KEY")})
    async with stdio_client(params) as pipes, ClientSession(*pipes) as client:
        info = await client.initialize()
        assert info.server_info.name == "AssetEditorMCP"
        tools = (await client.list_tools()).tools
        assert len({t.name for t in tools}) == 129
        assert all(t.description and t.input_schema["type"] == "object" for t in tools)
        status = await client.call_tool("ae_status", {})
        assert not status.is_error and json.loads(status.content[0].text) == status.structured_content
        assert str(status.structured_content["processId"]) == os.environ["ASSETEDITOR_MCP_PID"]
        assert status.structured_content["clientName"] == "Python"
        assert status.structured_content["accessSource"] == "client"
        caps = (await client.call_tool("ae_get_capabilities", {})).structured_content
        assert {t["name"] for t in caps["tools"]} == {t.name for t in tools}
        assert "XML_Editor" in caps["opensWithoutFile"]
        assert caps["gltfPluginLoaded"]
        assert caps["retargetPluginLoaded"] and caps["riderPluginLoaded"]
        assert caps["vfxPluginLoaded"]
        assert caps["cscPluginLoaded"]
        wave = {"packId": pack, "path": "audio/sdk.wav"}
        levels = (await client.call_tool("ae_audio_inspect", wave)).structured_content
        assert levels["audio"]["frames"] == 24000
        render = {**wave, "sourceSha256": levels["sourceSha256"], "targetPackId": pack, "targetPath": "audio/sdk.wem", "gainDb": -6}
        audio_plan = (await client.call_tool("ae_audio_convert", render)).structured_content
        assert (await client.call_tool("ae_audio_convert", {**render, "confirm": True, "expectedSha256": audio_plan["planSha256"]})).structured_content["applied"]
        encoded = (await client.call_tool("ae_audio_inspect", {**wave, "path": render["targetPath"]})).structured_content
        assert 0.11 < encoded["audio"]["rms"] < 0.15
        scene = {"packId": pack, "path": "scenes/sdk.csc"}
        header = (await client.call_tool("ae_csc_inspect", scene)).structured_content
        workflow = {"targetPackId": pack, "steps": [
            {**scene, "tool": "ae_csc_edit", "targetPath": "scenes/combo.csc", "sourceSha256": header["sourceSha256"],
             "options": {"duration": 3}},
            {**wave, "tool": "ae_audio_convert", "targetPath": "audio/combo.wav", "sourceSha256": levels["sourceSha256"],
             "options": {"startFrame": 1200, "endFrame": 6000}}]}
        composite = (await client.call_tool("ae_workflow_run", workflow)).structured_content
        assert composite["canApply"] and len(composite["steps"]) == 2
        applied = (await client.call_tool("ae_workflow_run", {**workflow, "confirm": True,
                                                            "expectedSha256": composite["planSha256"]})).structured_content
        assert applied["state"] == "complete" and len(applied["completed"]) == 2
        assert (await client.call_tool("ae_project_verify", {"packId": pack, "receipt": applied["receipt"]})).structured_content["complete"]
        mixed = (await client.call_tool("ae_audio_inspect", {**wave, "path": "audio/combo.wav"})).structured_content
        assert mixed["audio"]["frames"] == 4800
        patch = {**scene, "duration": 8, "focusPoint": [5, 4, -2], "sourceSha256": header["sourceSha256"],
                 "targetPackId": pack, "targetPath": "scenes/python.csc"}
        plan = (await client.call_tool("ae_csc_edit", patch)).structured_content
        assert (await client.call_tool("ae_csc_edit", {**patch, "confirm": True, "expectedSha256": plan["planSha256"]})).structured_content["applied"]
        assert (await client.call_tool("ae_csc_inspect", {**scene, "path": patch["targetPath"]})).structured_content["focusPoint"] == [5, 4, -2]
        effect = {"packId": pack, "path": "vfx/sdk.xml"}
        emitter = (await client.call_tool("ae_vfx_inspect", effect)).structured_content
        edit = {**effect, "id": "mist", "property": "life", "field": "max", "value": 3,
                "sourceSha256": emitter["sourceSha256"], "tier": 1, "targetPackId": pack, "targetPath": "vfx/python.xml"}
        revised = (await client.call_tool("ae_vfx_edit", edit)).structured_content
        assert revised["plan"]["details"]["after"] == ["2", "3", "2"]
        assert (await client.call_tool("ae_vfx_edit", {**edit, "confirm": True, "expectedSha256": revised["planSha256"]})).structured_content["applied"]
        remap = {"packId": pack, "path": "sdk.anim", "skeletonPackId": pack, "skeletonPath": "sdk-target.anim",
                 "targetPackId": pack, "targetPath": "mapped.anim"}
        draft = (await client.call_tool("ae_animation_retarget", remap)).structured_content
        assert draft["plan"]["details"]["settings"]["matched"] == 2
        assert (await client.call_tool("ae_animation_retarget", {**remap, "confirm": True, "expectedSha256": draft["planSha256"]})).structured_content["applied"]
        clip = {"packId": pack, "path": "sdk.anim", "targetPackId": pack, "targetPath": "python.anim",
                "firstFrame": 2, "lastFrame": 5}
        cut = (await client.call_tool("ae_animation_trim", clip)).structured_content
        assert (await client.call_tool("ae_animation_trim", {**clip, "confirm": True, "expectedSha256": cut["planSha256"]})).structured_content["applied"]
        pose = (await client.call_tool("ae_animation_sample", {"packId": pack, "path": "python.anim", "frame": 1})).structured_content
        assert pose["frameCount"] == 4 and pose["bones"][0]["translation"][0] == 3
        glb = {"packId": pack, "path": "sdk-body.rigid_model_v2", "fileName": "python.glb"}
        plan = (await client.call_tool("ae_gltf_export", glb)).structured_content
        assert not plan["applied"]
        export = await client.call_tool("ae_gltf_export", {**glb, "confirm": True, "expectedSha256": plan["planSha256"]})
        assert export.structured_content["applied"]
        asset = (await client.call_tool("ae_gltf_inspect", {"fileName": "python.glb"})).structured_content
        assert plan["plan"]["sha256"] == asset["sourceSha256"] and asset["scene"]["triangles"] == 214
        editor = {"editorId": "XML_Editor"}
        assert (await client.call_tool("ae_editor_capabilities", editor)).structured_content["canOpenWithoutFile"]
        assert not (await client.call_tool("ae_editor_state", {"tabId": tab})).structured_content["ownedBySession"]
        assert (await client.call_tool("ae_close_tab", {"tabId": tab, "confirm": True})).is_error
        own = (await client.call_tool("ae_open_editor", editor)).structured_content["tabId"]
        assert (await client.call_tool("ae_editor_state", {"tabId": own})).structured_content["canClose"]
        assert (await client.call_tool("ae_close_tab", {"tabId": own, "confirm": True})).structured_content["closed"]
        scene = (await client.call_tool("ae_kitbash_scene", {"tabId": tab})).structured_content
        mesh = next(n for n in scene["items"] if n.get("mesh", {}).get("lod") == 0)
        vertex = (await client.call_tool("ae_kitbash_geometry", {"tabId": tab, "nodeId": mesh["nodeId"], "ids": [0]})).structured_content
        assert len(vertex["items"][0]["worldPosition"]) == 3 and len(vertex["sourceSha256"]) == 64
        texture = await client.call_tool("ae_texture_preview", {"packId": pack, "path": "sdk-colour.dds", "channel": "red"})
        assert texture.structured_content["width"] == 4 and texture.structured_content["format"] == "DXT1"
        pixel_png = base64.b64decode(next(b for b in texture.content if b.type == "image").data, validate=True)
        assert hashlib.sha256(pixel_png).hexdigest().upper() == texture.structured_content["sha256"]
        arg = {"packId": pack, "path": "sdk/python.txt"}
        assert (await client.call_tool("ae_read_text", arg)).is_error
        value = "AssetEditor 变体 · Python"
        assert not (await client.call_tool("ae_write_text", {**arg, "text": value})).is_error
        result = await client.call_tool("ae_read_text", arg)
        assert result.structured_content["text"] == value == json.loads(result.content[0].text)["text"]
        entry = {**arg, "targetPath": "sdk/python-copy.txt"}
        batch = {"targetPackId": pack, "files": [entry, entry]}
        prepared = (await client.call_tool("ae_project_copy", batch)).structured_content
        assert prepared["summary"]["repeatedReferences"] == 1
        applied = await client.call_tool("ae_project_copy", {**batch, "confirm": True, "expectedSha256": prepared["planSha256"]})
        assert applied.structured_content["state"] == "complete"
        checked = await client.call_tool("ae_project_verify", {"packId": pack, "receipt": prepared["receipt"]})
        assert checked.structured_content["matching"] == 1
        options = {"packId": pack, "path": "sdk.variantmeshdefinition", "tabId": tab, "size": 256, "multiView": True}
        preview = await client.call_tool("ae_vmd_preview", options)
        assert [v["yaw"] for v in preview.structured_content["views"]] == [15, 105, 195, 285]
        again = await client.call_tool("ae_vmd_preview", {**options, "compareTo": preview.structured_content["previewId"]})
        assert all(v["difference"]["changedPixels"] < 100 for v in again.structured_content["views"])
        image = next(b for b in preview.content if b.type == "image")
        png = base64.b64decode(image.data, validate=True)
        assert image.mime_type == "image/png" and png.startswith(b"\x89PNG")
        assert hashlib.sha256(png).hexdigest().upper() == preview.structured_content["sha256"]
        print(f"Python MCP {info.protocol_version} | {len(tools)} tools | editor and session checks, error, UTF-8, PNG {len(png)} bytes OK")


asyncio.run(main())
