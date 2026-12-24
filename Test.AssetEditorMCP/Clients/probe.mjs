import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js';

const [exe, packId, tabId] = process.argv.slice(2);
const config = JSON.parse(execFileSync(exe, ['--config', 'vscode'], { encoding: 'utf8', windowsHide: true }));
const { command, args, type } = config.servers.asseteditor;
assert.equal(command, exe);
assert.equal(type, 'stdio');
assert.deepEqual(args, []);
const { ASSETEDITOR_MCP_PID, ASSETEDITOR_MCP_CLIENT_KEY } = process.env;
const transport = new StdioClientTransport({ command, args, env: { ASSETEDITOR_MCP_PID, ASSETEDITOR_MCP_CLIENT_KEY } });
const client = new Client({ name: 'asseteditor-integration', version: '2.0.1' });
try {
    await client.connect(transport);
    assert.equal(client.getServerVersion().name, 'AssetEditorMCP');
    const { tools } = await client.listTools();
    assert.equal(new Set(tools.map(t => t.name)).size, 129);
    assert(tools.every(t => t.description && t.inputSchema.type === 'object'));
    const call = (name, input) => client.callTool({ name, arguments: input });
    const status = await call('ae_status', {});
    assert.equal(String(status.structuredContent.processId), process.env.ASSETEDITOR_MCP_PID);
    assert.equal(status.structuredContent.clientName, 'TypeScript');
    assert.equal(status.structuredContent.accessSource, 'client');
    assert.deepEqual(JSON.parse(status.content[0].text), status.structuredContent);
    const caps = (await call('ae_get_capabilities', {})).structuredContent;
    assert.deepEqual(new Set(caps.tools.map(t => t.name)), new Set(tools.map(t => t.name)));
    assert(caps.opensWithoutFile.includes('XML_Editor'));
    assert(caps.gltfPluginLoaded);
    const bank = {packId, path: 'audio/sdk.bnk', id: 4000000001};
    const index = (await call('ae_soundbank_inspect', bank)).structuredContent;
    assert.equal(index.items[0].kind, 'media');
    const media = {...bank, sourceSha256: index.sourceSha256, targetPackId: packId, targetPath: 'audio/frombank.wem'};
    const extraction = (await call('ae_soundbank_extract', media)).structuredContent;
    const sound = await call('ae_soundbank_extract', {...media, confirm: true, expectedSha256: extraction.planSha256});
    assert.equal(sound.structuredContent.written.bytes, index.items[0].bytes);
    const prefab = {packId, path: 'prefabs/sdk.bmd'};
    const objects = (await call('ae_bmd_inspect', prefab)).structuredContent;
    assert.equal(objects.total, 5);
    // Continue from the other SDK's committed scene, with our own key and connection.
    const csc = {packId, path: 'scenes/combo.csc'};
    let header;
    for (let i = 0; i < 100 && !header; i++) {
        const reply = await call('ae_csc_inspect', csc);
        if (!reply.isError) header = reply.structuredContent;
        else await new Promise(resolve => setTimeout(resolve, 100));
    }
    assert.equal(header?.duration, 3, 'Expected the scene created by Python');
    const workflow = { targetPackId: packId, steps: [
        {...prefab, tool: 'link_csc', sourceSha256: objects.sourceSha256, targetPath: 'prefabs/combo.bmd',
            options: {index: 0, scenePath: 'scenes/linked-ts.csc'}},
        {...csc, tool: 'ae_csc_edit', sourceSha256: header.sourceSha256, targetPath: 'scenes/linked-ts.csc', options: {duration: 5}}
    ] };
    const linkedPlan = (await call('ae_workflow_run', workflow)).structuredContent;
    const linked = (await call('ae_workflow_run', {...workflow, confirm: true, expectedSha256: linkedPlan.planSha256})).structuredContent;
    assert.equal(linked.state, 'complete');
    const linkedScene = (await call('ae_bmd_inspect', {packId, path: 'prefabs/combo.bmd', kind: 'csc'})).structuredContent;
    assert.equal(linkedScene.items[0].reference, 'scenes/linked-ts.csc');
    assert.equal((await call('ae_csc_inspect', {packId, path: 'scenes/linked-ts.csc'})).structuredContent.duration, 5);
    assert.equal((await call('ae_csc_inspect', csc)).structuredContent.sourceSha256, header.sourceSha256);
    console.log('Workflow SDK handoff: Python CSC 3s -> TypeScript CSC 5s and linked prefab. Original unchanged.');
    const move = {...prefab, sourceSha256: objects.sourceSha256, kind: 'prop', index: 0, position: [1, 2, 3],
        targetPackId: packId, targetPath: 'prefabs/ts.bmd'};
    const movePlan = (await call('ae_bmd_move', move)).structuredContent;
    assert((await call('ae_bmd_move', {...move, confirm: true, expectedSha256: movePlan.planSha256})).structuredContent.applied);
    assert.deepEqual((await call('ae_bmd_inspect', {packId, path: move.targetPath})).structuredContent.items[0].position, move.position);
    const bundle = {packId, path: 'sdk.animpack'};
    const entries = (await call('ae_animpack_entries', bundle)).structuredContent;
    assert.equal(entries.entryCount, 3);
    const extract = {...bundle, index: 0, sourceSha256: entries.sourceSha256, action: 'extract', targetPackId: packId, targetPath: 'node.anim'};
    const pending = (await call('ae_animpack_edit', extract)).structuredContent;
    const extracted = await call('ae_animpack_edit', {...extract, confirm: true, expectedSha256: pending.planSha256});
    assert.equal(extracted.structuredContent.written.sha256, entries.items[0].sha256);
    const bind = {packId, path: 'sdk-rig.anim'};
    const skeleton = (await call('ae_skeleton_inspect', bind)).structuredContent;
    const editRig = {...bind, boneId: 0, translation: [.25, 0, 0], sourceSha256: skeleton.sourceSha256, targetPackId: packId, targetPath: 'node_rig.anim'};
    const rigPlan = (await call('ae_skeleton_edit', editRig)).structuredContent;
    assert((await call('ae_skeleton_edit', {...editRig, confirm: true, expectedSha256: rigPlan.planSha256})).structuredContent.applied);
    const newRig = (await call('ae_skeleton_inspect', {packId, path: 'node_rig.anim', inversePath: 'node_rig.bone_inv_trans_mats'})).structuredContent;
    assert.equal(newRig.inverse.maxAbsoluteError, 0);
    assert.deepEqual(newRig.bones[1].worldPosition, [.25, 1, 0]);
    const rider = {packId, path: 'sdk.anim', mountPackId: packId, mountPath: 'sdk.anim', techPackId: packId, techPath: 'sdk-rig.anim',
        attachBone: 'child', direction: 'attached', targetPackId: packId, targetPath: 'rider.anim'};
    const riderPlan = (await call('ae_animation_rider', rider)).structuredContent;
    assert((await call('ae_animation_rider', {...rider, confirm: true, expectedSha256: riderPlan.planSha256})).structuredContent.applied);
    const glb = {packId, path: 'sdk-body.rigid_model_v2', fileName: 'node.glb'};
    const prepared = (await call('ae_gltf_export', glb)).structuredContent;
    assert((await call('ae_gltf_export', {...glb, confirm: true, expectedSha256: prepared.planSha256})).structuredContent.applied);
    const incoming = {fileName: glb.fileName, targetPackId: packId, targetPath: 'sdk/node.rigid_model_v2'};
    const checked = (await call('ae_gltf_import', incoming)).structuredContent;
    const built = (await call('ae_gltf_import', {...incoming, confirm: true, expectedSha256: checked.planSha256})).structuredContent;
    assert.equal(built.plan.model.triangles, 214);
    const editor = { editorId: 'XML_Editor' };
    assert((await call('ae_editor_capabilities', editor)).structuredContent.canOpenWithoutFile);
    assert.equal((await call('ae_editor_state', { tabId })).structuredContent.ownedBySession, false);
    assert((await call('ae_close_tab', { tabId, confirm: true })).isError);
    const own = (await call('ae_open_editor', editor)).structuredContent.tabId;
    assert((await call('ae_editor_state', { tabId: own })).structuredContent.canClose);
    assert((await call('ae_close_tab', { tabId: own, confirm: true })).structuredContent.closed);
    const scene = (await call('ae_kitbash_scene', { tabId })).structuredContent;
    const nodeId = scene.items.find(n => n.mesh?.lod === 0).nodeId;
    const faces = (await call('ae_kitbash_geometry', { tabId, nodeId, element: 'faces', limit: 1 })).structuredContent;
    assert.equal(faces.items[0].vertexIds.length, 3);
    const conversion = {packId, path: 'sdk-colour.dds', targetPackId: packId, targetPath: 'sdk/typescript.png'};
    const plan = (await call('ae_texture_convert', conversion)).structuredContent;
    assert.equal(plan.applied, false);
    const saved = await call('ae_texture_convert', {...conversion, confirm: true, expectedSha256: plan.planSha256});
    assert.equal(saved.structuredContent.written.sha256, plan.plan.sha256);
    const texture = (await call('ae_texture_preview', {packId, path: conversion.targetPath})).structuredContent;
    assert.equal(texture.sourceSha256, plan.plan.sha256);
    assert.equal(faces.sourceSha256.length, 64);
    const arg = { packId, path: 'sdk/node.txt' };
    assert((await call('ae_read_text', arg)).isError);
    const text = 'AssetEditor 变体 · TypeScript';
    assert(!(await call('ae_write_text', { ...arg, text })).isError);
    const read = await call('ae_read_text', arg);
    assert.equal(read.structuredContent.text, text);
    assert.equal(JSON.parse(read.content[0].text).text, text);
    const batch = {targetPackId: packId, files: [{...arg, targetPath: 'sdk/node-copy.txt'}]};
    const copy = (await call('ae_project_copy', batch)).structuredContent;
    const done = await call('ae_project_copy', {...batch, confirm: true, expectedSha256: copy.planSha256});
    assert.equal(done.structuredContent.state, 'complete');
    assert((await call('ae_project_verify', {packId, receipt: copy.receipt})).structuredContent.complete);
    const options = { packId, tabId, path: 'sdk.variantmeshdefinition', size: 256, multiView: true };
    const view = await call('ae_vmd_preview', options);
    assert.deepEqual(view.structuredContent.views.map(v => v.yaw), [15, 105, 195, 285]);
    const again = await call('ae_vmd_preview', { ...options, compareTo: view.structuredContent.previewId });
    assert(again.structuredContent.views.every(v => v.difference.changedPixels < 100));
    const image = view.content.find(b => b.type === 'image');
    assert.equal(image.mimeType, 'image/png');
    const png = Buffer.from(image.data, 'base64');
    assert.equal(png.readUInt32BE(), 0x89504e47);
    assert.equal(createHash('sha256').update(png).digest('hex').toUpperCase(), view.structuredContent.sha256);
    console.log('TypeScript MCP |', tools.length, 'tools | editor and session checks, error, UTF-8, PNG', png.length, 'bytes OK');
} finally {
    await client.close();
}
