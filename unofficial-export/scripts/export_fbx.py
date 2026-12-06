"""Export a finished Charakuru avatar (.blend) to a Unity-ready FBX bundle.

Independent add-on script (not part of the upstream kit). It never saves the
.blend: every change it makes for the export is undone before it returns.

CLI (Blender 5.2+):
  blender -b exports/avatar.blend --python export_fbx.py -- --out exports/fbx [--armature NAME] [--force]
From Blender MCP / Python console:
  import runpy; runpy.run_path("export_fbx.py", run_name="charakuru_fbx")["run"](["--out", "C:/.../exports/fbx"])

Output folder:
  avatar.fbx          armature + meshes + shape keys, textures embedded
  textures/           the same textures as loose PNG/JPG files
  avatar-meta.json    what FBX cannot hold: VRM meta, humanoid map,
                      expressions, spring bones, colliders, material hints
Prints one line "CHARAKURU_FBX_OK {json}" on success.
"""
import argparse
import json
import os
import re
import shutil
import sys
import tempfile
from pathlib import Path

import bpy

HUMAN_BONES = [
    'hips', 'spine', 'chest', 'upper_chest', 'neck', 'head', 'left_eye', 'right_eye', 'jaw',
    'left_upper_leg', 'left_lower_leg', 'left_foot', 'left_toes',
    'right_upper_leg', 'right_lower_leg', 'right_foot', 'right_toes',
    'left_shoulder', 'left_upper_arm', 'left_lower_arm', 'left_hand',
    'right_shoulder', 'right_upper_arm', 'right_lower_arm', 'right_hand',
]
for side in ('left', 'right'):
    for finger, parts in (('thumb', ('metacarpal', 'proximal', 'distal')),
                          ('index', ('proximal', 'intermediate', 'distal')),
                          ('middle', ('proximal', 'intermediate', 'distal')),
                          ('ring', ('proximal', 'intermediate', 'distal')),
                          ('little', ('proximal', 'intermediate', 'distal'))):
        HUMAN_BONES += [f'{side}_{finger}_{p}' for p in parts]

PRESET_EXPRESSIONS = ['happy', 'angry', 'sad', 'relaxed', 'surprised', 'aa', 'ih', 'ou', 'ee', 'oh',
                      'blink', 'blink_left', 'blink_right', 'look_up', 'look_down', 'look_left',
                      'look_right', 'neutral']


def attr(obj, path, default=None):
    """Follow a dotted attribute path; return default if any step is missing."""
    for name in path.split('.'):
        if obj is None:
            return default
        obj = getattr(obj, name, None)
    return default if obj is None else obj


def plain(value):
    if isinstance(value, (str, int, float, bool)) or value is None:
        return value
    try:
        return [plain(v) for v in value]
    except TypeError:
        return str(value)


def safe_name(name):
    return re.sub(r'[\\/:*?"<>|\x00-\x1f]', '_', name).strip() or 'texture'


# ---------------------------------------------------------------- selection

def pick_armature(name=None):
    arms = [o for o in bpy.data.objects if o.type == 'ARMATURE']
    if name:
        arms = [o for o in arms if o.name == name]
    if not arms:
        raise ValueError('No armature found' + (f': {name}' if name else ''))
    vrm1 = [o for o in arms if attr(o, 'data.vrm_addon_extension.spec_version') == '1.0']
    pool = vrm1 or arms
    if len(pool) > 1:
        raise ValueError('Several armatures; pass --armature: ' + ', '.join(o.name for o in pool))
    return pool[0]


def skinned_meshes(rig):
    meshes = []
    for o in bpy.data.objects:
        if o.type != 'MESH':
            continue
        uses_rig = any(m.type == 'ARMATURE' and m.object == rig for m in o.modifiers)
        if uses_rig or o.parent == rig:
            meshes.append(o)
    if not meshes:
        raise ValueError('No mesh is bound to armature ' + rig.name)
    return meshes


# ---------------------------------------------------------------- materials

def image_from_texture_info(info):
    return attr(info, 'index.source')


def linked_image(socket, depth=0):
    """Find the first image feeding a socket, walking a few nodes upstream."""
    if socket is None or not socket.is_linked or depth > 6:
        return None
    node = socket.links[0].from_node
    if node.type == 'TEX_IMAGE' and node.image:
        return node.image
    for inp in node.inputs:
        img = linked_image(inp, depth + 1)
        if img:
            return img
    return None


def material_hint(mat):
    """Collect the base/normal/emission images and alpha mode of a material."""
    mt = attr(mat, 'vrm_addon_extension.mtoon1')
    hint = dict(name=mat.name, mtoon=bool(attr(mt, 'enabled', False)))
    base = normal = emission = None
    color = list(mat.diffuse_color)
    alpha_mode = 'BLEND' if getattr(mat, 'surface_render_method', '') == 'BLENDED' else 'OPAQUE'
    cutoff = 0.5
    if hint['mtoon']:
        base = image_from_texture_info(attr(mt, 'pbr_metallic_roughness.base_color_texture'))
        normal = image_from_texture_info(attr(mt, 'normal_texture'))
        emission = image_from_texture_info(attr(mt, 'emissive_texture'))
        color = plain(attr(mt, 'pbr_metallic_roughness.base_color_factor', color))
        alpha_mode = attr(mt, 'alpha_mode', alpha_mode)
        cutoff = attr(mt, 'alpha_cutoff', cutoff)
        hint['shade_color'] = plain(attr(mt, 'extensions.vrmc_materials_mtoon.shade_color_factor'))
        hint['shade_texture'] = attr(image_from_texture_info(
            attr(mt, 'extensions.vrmc_materials_mtoon.shade_multiply_texture')), 'name')
    if mat.use_nodes and mat.node_tree:
        bsdf = next((n for n in mat.node_tree.nodes if n.type == 'BSDF_PRINCIPLED'), None)
        if bsdf:
            base = base or linked_image(bsdf.inputs.get('Base Color'))
            normal = normal or linked_image(bsdf.inputs.get('Normal'))
            emission = emission or linked_image(bsdf.inputs.get('Emission Color'))
        if base is None:
            base = next((n.image for n in mat.node_tree.nodes if n.type == 'TEX_IMAGE' and n.image), None)
    hint.update(color=plain(color), alpha_mode=alpha_mode, alpha_cutoff=cutoff)
    return hint, dict(base=base, normal=normal, emission=emission)


def export_image(img, folder, used):
    """Write an image as a loose file; return the file name."""
    if img.name in used:
        return used[img.name]
    ext = '.jpg' if img.file_format == 'JPEG' else '.png'
    stem = safe_name(Path(img.name).stem)
    name, n = stem + ext, 1
    while name in used.values():
        n += 1
        name = f'{stem}_{n}{ext}'
    path = folder / name
    src = bpy.path.abspath(img.filepath) if img.filepath else ''
    if not img.packed_file and src and os.path.isfile(src) and Path(src).suffix.lower() == ext:
        shutil.copyfile(src, path)
    else:
        img.save(filepath=str(path))
    used[img.name] = name
    return name


def build_proxy(hint, images, files_by_image, folder):
    """A plain Principled BSDF material that the FBX exporter can read."""
    mat = bpy.data.materials.new(hint['name'])
    mat.use_nodes = True
    nodes, links = mat.node_tree.nodes, mat.node_tree.links
    bsdf = next(n for n in nodes if n.type == 'BSDF_PRINCIPLED')
    color = (hint['color'] + [1, 1, 1, 1])[:4]
    bsdf.inputs['Base Color'].default_value = color
    bsdf.inputs['Alpha'].default_value = color[3]

    def tex(img, non_color=False):
        loaded = bpy.data.images.load(str(folder / files_by_image[img.name]), check_existing=True)
        if non_color:
            loaded.colorspace_settings.name = 'Non-Color'
        node = nodes.new('ShaderNodeTexImage')
        node.image = loaded
        return node

    if images['base']:
        t = tex(images['base'])
        links.new(t.outputs['Color'], bsdf.inputs['Base Color'])
        if hint['alpha_mode'] in ('BLEND', 'MASK'):
            links.new(t.outputs['Alpha'], bsdf.inputs['Alpha'])
    if images['normal']:
        t = tex(images['normal'], non_color=True)
        nm = nodes.new('ShaderNodeNormalMap')
        links.new(t.outputs['Color'], nm.inputs['Color'])
        links.new(nm.outputs['Normal'], bsdf.inputs['Normal'])
    if images['emission']:
        t = tex(images['emission'])
        links.new(t.outputs['Color'], bsdf.inputs['Emission Color'])
        bsdf.inputs['Emission Strength'].default_value = 1.0
    return mat


# ---------------------------------------------------------------- VRM data

def vrm_metadata(rig):
    ext = attr(rig, 'data.vrm_addon_extension')
    if ext is None:
        return None
    vrm1 = attr(ext, 'vrm1')
    meta = attr(vrm1, 'meta')
    out = dict(spec_version=attr(ext, 'spec_version'))
    if meta is not None:
        out['meta'] = dict(
            name=attr(meta, 'vrm_name'), version=attr(meta, 'version'),
            authors=[a.value for a in attr(meta, 'authors', [])],
            avatar_permission=attr(meta, 'avatar_permission'), commercial_usage=attr(meta, 'commercial_usage'),
            credit_notation=attr(meta, 'credit_notation'), modification=attr(meta, 'modification'),
            allow_redistribution=attr(meta, 'allow_redistribution'),
            allow_excessively_violent_usage=attr(meta, 'allow_excessively_violent_usage'),
            allow_excessively_sexual_usage=attr(meta, 'allow_excessively_sexual_usage'),
            allow_political_or_religious_usage=attr(meta, 'allow_political_or_religious_usage'),
            allow_antisocial_or_hate_usage=attr(meta, 'allow_antisocial_or_hate_usage'),
            license_url=attr(meta, 'license_url'), other_license_url=attr(meta, 'other_license_url'))
    humanoid = {}
    for hb in HUMAN_BONES:
        bone = attr(vrm1, f'humanoid.human_bones.{hb}.node.bone_name')
        if bone:
            humanoid[hb] = bone
    out['humanoid'] = humanoid

    def binds(expr):
        return dict(
            morph_target_binds=[dict(mesh=attr(b, 'node.mesh_object_name'), shape_key=attr(b, 'index'),
                                     weight=attr(b, 'weight')) for b in attr(expr, 'morph_target_binds', [])],
            is_binary=attr(expr, 'is_binary'))
    expressions = {}
    for name in PRESET_EXPRESSIONS:
        expr = attr(vrm1, f'expressions.preset.{name}')
        if expr is not None and len(attr(expr, 'morph_target_binds', [])):
            expressions[name] = binds(expr)
    for expr in attr(vrm1, 'expressions.custom', []):
        expressions[attr(expr, 'custom_name', 'custom')] = dict(binds(expr), custom=True)
    out['expressions'] = expressions

    sb = attr(ext, 'spring_bone1')
    out['colliders'] = [dict(
        name=attr(c, 'name'), bone=attr(c, 'node.bone_name'), shape=attr(c, 'shape_type'),
        offset=plain(attr(c, 'shape.sphere.offset') if attr(c, 'shape_type') == 'Sphere' else attr(c, 'shape.capsule.offset')),
        tail=plain(attr(c, 'shape.capsule.tail')),
        radius=attr(c, 'shape.sphere.radius') if attr(c, 'shape_type') == 'Sphere' else attr(c, 'shape.capsule.radius'),
    ) for c in attr(sb, 'colliders', [])]
    out['collider_groups'] = [dict(name=attr(g, 'vrm_name'),
                                   colliders=[attr(r, 'collider_name') for r in attr(g, 'colliders', [])])
                              for g in attr(sb, 'collider_groups', [])]
    out['springs'] = [dict(
        name=attr(s, 'vrm_name'),
        collider_groups=[attr(r, 'collider_group_name') for r in attr(s, 'collider_groups', [])],
        joints=[dict(bone=attr(j, 'node.bone_name'), hit_radius=attr(j, 'hit_radius'),
                     stiffness=attr(j, 'stiffness'), gravity_power=attr(j, 'gravity_power'),
                     gravity_dir=plain(attr(j, 'gravity_dir')), drag_force=attr(j, 'drag_force'))
                for j in attr(s, 'joints', [])],
    ) for s in attr(sb, 'springs', [])]
    return out


# ---------------------------------------------------------------- verify

def summary(rig, meshes):
    return dict(
        bones=sorted(b.name for b in rig.data.bones),
        meshes={m.name: dict(
            vertices=len(m.data.vertices),
            shape_keys=sorted(k.name for k in m.data.shape_keys.key_blocks[1:]) if m.data.shape_keys else [])
            for m in meshes})


def verify(fbx_path, expected):
    """Import the FBX into a throwaway scene and compare with the source."""
    view_layer = bpy.context.view_layer
    coll = bpy.data.collections.new('charakuru_fbx_verify')
    bpy.context.scene.collection.children.link(coll)
    prev_active = view_layer.active_layer_collection
    before = set(bpy.data.objects)
    before_data = {k: set(getattr(bpy.data, k)) for k in ('meshes', 'armatures', 'materials', 'images', 'actions')}
    try:
        view_layer.active_layer_collection = view_layer.layer_collection.children[coll.name]
        bpy.ops.import_scene.fbx(filepath=str(fbx_path), use_image_search=False, use_anim=False)
        new = [o for o in bpy.data.objects if o not in before]
        arms = [o for o in new if o.type == 'ARMATURE']
        problems = []
        if len(arms) != 1:
            problems.append(f'expected 1 armature, got {len(arms)}')
        else:
            got = sorted(b.name for b in arms[0].data.bones)
            missing = sorted(set(expected['bones']) - set(got))
            if missing:
                problems.append('missing bones: ' + ', '.join(missing[:10]))
        got_meshes = {re.sub(r'\.\d{3,}$', '', o.name): o for o in new if o.type == 'MESH'}
        for name, exp in expected['meshes'].items():
            m = got_meshes.get(name)
            if m is None:
                problems.append('missing mesh: ' + name)
                continue
            keys = sorted(k.name for k in m.data.shape_keys.key_blocks[1:]) if m.data.shape_keys else []
            if keys != exp['shape_keys']:
                problems.append(f'{name}: shape keys differ ({len(keys)} vs {len(exp["shape_keys"])})')
            if not m.data.materials or all(s is None for s in m.data.materials):
                problems.append(f'{name}: no material')
        textured = sum(1 for o in got_meshes.values() for mat in o.data.materials if mat and mat.node_tree and
                       any(n.type == 'TEX_IMAGE' and n.image for n in mat.node_tree.nodes))
        return problems, dict(armatures=len(arms), meshes=len(got_meshes), textured_material_slots=textured)
    finally:
        bpy.data.batch_remove([o for o in bpy.data.objects if o not in before])
        for k, old in before_data.items():
            bpy.data.batch_remove([d for d in getattr(bpy.data, k) if d not in old])
        view_layer.active_layer_collection = prev_active
        bpy.data.collections.remove(coll)


# ---------------------------------------------------------------- main

def export(out_dir, armature=None, force=False, name='avatar'):
    out_dir = Path(out_dir).resolve()
    if out_dir.exists() and any(out_dir.iterdir()) and not force:
        raise FileExistsError(f'{out_dir} is not empty; pass --force to replace it')
    rig = pick_armature(armature)
    meshes = skinned_meshes(rig)
    warnings = [f'{o.name}: scale {tuple(round(s, 4) for s in o.scale)} is not 1'
                for o in [rig] + meshes if any(abs(s - 1) > 1e-4 for s in o.scale)]
    expected = summary(rig, meshes)

    out_dir.parent.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix='.charakuru_fbx_', dir=out_dir.parent))
    textures = stage / 'textures'
    textures.mkdir()
    swaps = []            # (mesh, slot index, original material)
    renamed = []          # (original material, original name)
    proxies = []
    prev_mode = bpy.context.mode
    selected = [o for o in bpy.context.view_layer.objects if o.select_get()] if bpy.context.view_layer else []
    active = bpy.context.view_layer.objects.active if bpy.context.view_layer else None
    try:
        if prev_mode != 'OBJECT' and bpy.ops.object.mode_set.poll():
            bpy.ops.object.mode_set(mode='OBJECT')
        files, hints, proxy_for = {}, [], {}
        for mesh in meshes:
            for i, slot in enumerate(mesh.material_slots):
                mat = slot.material
                if mat is None:
                    continue
                if mat.name not in proxy_for:
                    hint, images = material_hint(mat)
                    for key, img in images.items():
                        if img is not None:
                            hint[key + '_texture'] = export_image(img, textures, files)
                    hints.append(hint)
                    original_name = mat.name
                    renamed.append((mat, original_name))
                    mat.name = original_name + '__charakuru_src'
                    proxy = build_proxy(hint, images, files, textures)
                    proxy.name = original_name
                    proxies.append(proxy)
                    proxy_for[original_name] = proxy
                    proxy_for[mat.name] = proxy
                if slot.link == 'OBJECT':
                    swaps.append((mesh, i, mat, 'OBJECT'))
                    slot.material = proxy_for[mat.name]
                else:
                    swaps.append((mesh, i, mat, 'DATA'))
                    mesh.data.materials[i] = proxy_for[mat.name]

        for o in bpy.context.view_layer.objects:
            o.select_set(False)
        for o in [rig] + meshes:
            o.hide_set(False)
            o.select_set(True)
        bpy.context.view_layer.objects.active = rig
        fbx_path = stage / f'{name}.fbx'
        result = bpy.ops.export_scene.fbx(
            filepath=str(fbx_path), use_selection=True, object_types={'ARMATURE', 'MESH'},
            use_mesh_modifiers=False, mesh_smooth_type='FACE', use_tspace=False,
            add_leaf_bones=False, primary_bone_axis='Y', secondary_bone_axis='X',
            armature_nodetype='NULL', use_armature_deform_only=False,
            bake_anim=False, axis_forward='-Z', axis_up='Y',
            apply_unit_scale=True, apply_scale_options='FBX_SCALE_ALL', bake_space_transform=False,
            path_mode='COPY', embed_textures=True)
        if result != {'FINISHED'}:
            raise RuntimeError(f'FBX export failed: {result}')
    finally:
        for mesh, i, mat, link in reversed(swaps):
            if link == 'OBJECT':
                mesh.material_slots[i].material = mat
            else:
                mesh.data.materials[i] = mat
        for p in proxies:
            imgs = [n.image for n in p.node_tree.nodes if n.type == 'TEX_IMAGE' and n.image]
            bpy.data.materials.remove(p)
            for img in imgs:
                if img.users == 0:
                    bpy.data.images.remove(img)
        for mat, original_name in renamed:
            mat.name = original_name
        if bpy.context.view_layer:
            for o in bpy.context.view_layer.objects:
                o.select_set(o in selected)
            bpy.context.view_layer.objects.active = active

    try:
        problems, imported = verify(fbx_path, expected)
    except Exception:
        shutil.rmtree(stage, ignore_errors=True)
        raise
    if problems:
        shutil.rmtree(stage, ignore_errors=True)
        raise RuntimeError('FBX verification failed: ' + '; '.join(problems))

    meta = dict(
        generator='charakuru-export/export_fbx.py', source_blend=bpy.data.filepath or None,
        armature=rig.name, fbx=f'{name}.fbx', textures=sorted(files.values()),
        materials=hints, vrm=vrm_metadata(rig),
        not_in_fbx=['spring bones', 'colliders', 'expressions (only raw shape keys)', 'MToon shading', 'VRM meta'])
    (stage / f'{name}-meta.json').write_text(json.dumps(meta, ensure_ascii=False, indent=2), encoding='utf-8')

    if out_dir.exists():
        shutil.rmtree(out_dir)
    stage.replace(out_dir)
    report = dict(out=str(out_dir), fbx=str(out_dir / f'{name}.fbx'),
                  bytes=(out_dir / f'{name}.fbx').stat().st_size, bones=len(expected['bones']),
                  meshes=len(meshes), shape_keys=sum(len(m['shape_keys']) for m in expected['meshes'].values()),
                  textures=len(files), imported=imported, warnings=warnings,
                  vrm_found=meta['vrm'] is not None and bool(meta['vrm'].get('humanoid')))
    print('CHARAKURU_FBX_OK ' + json.dumps(report, ensure_ascii=False))
    return report


def run(argv):
    parser = argparse.ArgumentParser(prog='export_fbx.py')
    parser.add_argument('--out', required=True, help='output folder, e.g. exports/fbx')
    parser.add_argument('--armature')
    parser.add_argument('--name', default='avatar')
    parser.add_argument('--force', action='store_true', help='replace a non-empty output folder')
    args = parser.parse_args(argv)
    return export(args.out, args.armature, args.force, args.name)


if __name__ == '__main__':
    run(sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else [])
