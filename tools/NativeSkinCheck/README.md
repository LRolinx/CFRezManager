# Native LTB skin checks

To locate a mesh before testing playback, use [cf-rez](../cf-rez/README.md) and check `skinMethod` and `skinError` in the `model_inspect` result.
The `model_export` tool writes embedded and compatible declared external clips to `model.rig.jsonl`. Check `numberedArm` links in `motions.json` and verify their playback in the target scene.

[LTB ↔ LTA conversion](../../README.en.md#file-conversion) uses the v25 skin reader. Compare weights per triangle corner because UV and weight seams can increase the rebuilt vertex count. Matrix palettes can replace direct draws.

[CF Rez Manager](../../README.en.md) · [Archive and search checks](../ArchiveCheck/README.md)

Thirteen WPF checks cover UV stability, front and back materials, autoplay, pause, clip navigation, the clip list, interpolated vertex motion, stable framing, restart, bind-pose restoration and static fallback. The test window stays off screen. In the viewer, switching materials retains the active clip and mesh bindings. With multiple clips, check that the arrows wrap between the first and last clips without selecting Bind pose. To check automatic binding with multiple archives, verify that the first compatible library automatically plays its first clip with a positive duration. Switching between related models reuses texture indexes and layout signatures for matching physical copies. Switch skins during playback and check that both primary and secondary textures change together while the arm selection stays fixed. Check that unmatched arms leave a textured body visible during playback. When a hand and a forearm share a slot, verify that they keep distinct materials during playback. Alternate between two archives with different pixels and verify that the image changes on every switch. On returning to an archive entry, verify that the cached materials match the original mesh slots. During playback of both the merchant model and its single-slot motion file, verify that the coins share the box texture and that the face keeps its own material. For repeated actors, check that each instance keeps the same material throughout playback. In arena openings PS1–PS3, check both slots against the small variant during playback. For shared scene effects, the viewer compares vertex positions, triangle indices, UVs and texture slots across physical copies.

The [Blender import](../../README.en.md#import-into-blender) uses the native skeleton and weights alongside the OBJ material data. The optional pose audit compares live samples with every channel key in the report.


[RF017 texture conflicts across 36 paths and eight archive combinations](../../docs/asset-mapping-register.md#rf017-texture-conflicts)

Missing mesh textures trigger an OBJ warning. Native skin checks still use the exported geometry and slot reports.

The native skin checks also run with the bounded model cache. Parent and child slot summaries stay separate for each physical copy.

Run on Windows with the .NET 8 SDK:

```powershell
dotnet run --project tools/NativeSkinCheck -c Release
```

The tool runs 115 checks without game files and writes `artifacts/native-skin-check/checks.tsv`. The checks cover direct draws, rigid effectors, global and remapped matrix palettes, slot 255 and node indices above 255, overlapping vertex ranges, per-corner overrides, unused vertices, multiple streams, raw and implicit weights, invalid ranges, skeletons, native pose transforms and CPU skinning. They also exercise compression modes 0–3, key events, binding translation and truncated data. Ordinary geometry, UV sets, texture slots and render-style indices must remain unchanged. The release workflow runs these checks before packaging.

On a Windows desktop with a Direct3D 11 adapter, run `dotnet run --project tools/NativeSkinCheck -c Release -- --gpu` for four additional checks. The offscreen window draws 99 parts with one shared texture, advances the pose and resizes without rebuilding WPF vertex positions. A skeleton above the shader limit exercises WPF fallback.

## Inspect a resource snapshot

```powershell
dotnet run --project tools/NativeSkinCheck -c Release -- `
  --resources C:\Snapshots\PView `
  --output C:\Reports\NativeSkin `
  --vertices
```

Input requires extracted files and a six-column `resource-manifest.tsv`: `archive`, `resource_path`, `size`, `archive_md5`, `sha256`, `extracted_path`. Each file's stored SHA-256 must match. Native D3D LTB header version 9/model version 25 and optional LZMA wrapping are supported within a 128 MiB bound. The current decoder captures LOD0 geometry and its complete indexed node hierarchy. Animation/footer validation remains the [structure audit](../LtbStructureAudit/README.md).

Outputs:

- `meshes.tsv`: method, counts, errors, canonical geometry and skin hashes, stored-weight stream/decoded offsets/stride and palette metadata.
- `draws.tsv`: triangle-index start/count, declared vertex bounds and direct bone sets or rigid effector.
- `nodes.tsv`: indexed hierarchy and serialized global bind matrices as float32 hexadecimal.
- `bone-usage.tsv`: weighted vertex/corner counts and float32 weight ranges per mesh/node. A vertex shared across draws can contribute to several nodes.
- `vertices.tsv`: four little-endian int32 node indices and four float32 weights per vertex when `--vertices` is present.
- `corner-overrides.tsv`: alternate bindings for individual triangle corners when `--vertices` is present.
- `inspection.tsv`: whether vertex values and native poses were requested. A run without `--vertices` clears both skin-detail tables to their headers.

Skin hashes cover vertices in source order, each with four int32 indices then four float32 weights. Sorted corner overrides follow as an int32 corner index and four interleaved int32-node/float32-weight pairs. Unused slots have node `-1` and weight zero. Geometry hashes compare capture with the ordinary decoder and include positions, indices, all UV sets, texture slots and render style.

## Binding rules and limits

`LithTechModelDecoder.TryDecodeWithSkinning` is an optional internal entry point. It attaches `NativeSkeleton` and per-mesh `NativeSkinning`; ordinary preview and OBJ decoding do not allocate these arrays. Invalid skin data reports a per-mesh error while retaining static geometry. Invalid hierarchy data rejects capture. Reading through the hierarchy does not establish that the remaining file is valid.

Direct bone sets apply to the actual triangle indices between successive cumulative ends. Vertex bounds alone cannot assign a bone. Shared vertices with different draw bindings retain corner overrides for a future exporter to split. Each active draw uses its stored leading weights and an implicit final weight of `1 - sum(previous weights)`; finite values are retained without clamping or normalization. Matrix-palette bytes address slots directly, without adding the minimum. Remapped global node IDs can exceed 255, and palette slot 255 is valid when in range.

The [recorded 37-file check](../../docs/evidence/native-skin-20261105-validation.tsv) independently reproduces 160 meshes, 141,464 vertices, 150,648 triangles, 2,395 draw groups and all 2,146 existing node records. It covers 88 direct and 72 rigid meshes, with no corner overrides or weights outside the unit interval. Matrix palettes currently have synthetic coverage only. Physical motion-version selection, rendered poses and skeletal animation export remain unverified. OBJ continues to export geometry and textures.

## Sample native poses

First produce a complete channel report, then inspect the matching snapshot:

```powershell
dotnet run --project tools/LtbStructureAudit -c Release -- `
  C:\Snapshots\PView C:\Reports\Channels --channels
dotnet run --project tools/NativeSkinCheck -c Release -- `
  --resources C:\Snapshots\PView --output C:\Reports\NativePose `
  --poses C:\Reports\Channels
```

The source must match the complete report's stored/decoded hashes, skeleton values and channel payload hashes. Every node needs supported position/rotation channels; partial channels, vertex animation and mismatched self binding indices/names reject pose inspection. External children are recorded as unselected. Each embedded animation contributes its first key, last key and the midpoint of its longest positive adjacent-key interval; a single-key animation contributes one pose.

Additional outputs:

- `pose-sources.tsv`: physical sources, animation/sample counts and the unselected-child status.
- `poses.tsv`: sampled frame indices/fraction/time, root translation and hashes of indexed local/global/skin matrices.
- `pose-nodes.tsv`: each sampled node's matrices in native column-vector order, as little-endian float32 hexadecimal.
- `pose-meshes.tsv`: vertex/override counts, binary offsets, exact position hashes and float32 bounds.
- `pose-vertices.bin`: consecutive XYZ float32 points, first in source vertex order and then in sorted corner-override order.

A resource audit clears prior pose tables and binary data before inspection. Without `--poses` they remain empty and the inspection marker says false. Rejected input cannot retain a previous completed pose summary. [Nine recorded checks](../../docs/evidence/native-pose-20261105-input-guards.tsv) exercise these guards.

`LithTechPoseEvaluator.Evaluate` accepts indexed endpoint samples, an interpolation fraction and the selected self binding's root translation. Returned matrices use System.Numerics row vectors, transposed from the serialized LTB convention. It composes local with parent transforms and applies the loader's rigid bind inverse before the animated global transform. Rotation-only nodes use the parent-relative bind offset. Quaternion interpolation follows the shortest arc; matrix conversion accounts for quaternion magnitude. `SkinVertex` applies finite weights without normalization and rejects unbound vertices. Callers must use `GetCornerSkin` for shared vertices with alternate draw palettes.

The [independent pose check](../../docs/evidence/native-pose-20261105-validation.tsv) covers 241 samples, 19,340 node poses and 1,100,023 vertex positions from 21 animated files. Sixteen other files have no embedded animation. The separate column-vector calculation differs by at most 0.000017543 in matrix components and 0.000008037 in vertex components. Rotation-only nodes are covered synthetically because this snapshot has no such flags. These samples do not validate continuous playback, blending, node controllers, external-child retargeting or export coordinate conversion. See [Blender validation](../../docs/asset-mapping-register.md#blender-skeletal-animation) for rendered mesh checks.

The separate [947-file body structure inventory](../../docs/evidence/character-bodies-20261105-structure-models.tsv) records skeletons, sockets and external motion declarations. It has no embedded animations and has not undergone this tool's vertex-skin/pose comparison. The [character context checks](../CharacterArmCheck/README.md) validate body texture selection and static OBJ/PNG output separately.

The [2,666-file CharacterItem inventory](../../docs/evidence/characteritem-all-20261105-structure-models.tsv) records embedded animation metadata and indexed bones, without applying this tool's pose/skin validation. The context suite includes CFT floats, deferred variant validation, unnumbered scalar fields, set hand/arm roles, Chaser base skins and UGC/LTA geometry. Successful texture exports and recorded animation names do not establish attachment transforms or playback compatibility.

For `CharacterItem.CFT#160`, the two Clan Backpack models each retain three named nodes and one embedded animation with a self-name match. Both have zero sockets; vertex-skinning, attachment and animation playback were not verified in this focused texture export. See the [record](../../docs/evidence/characteritem-socket-export-20261114.tsv).

The [196-file cache inventory](../../docs/asset-mapping-register.md#cft-catalog-and-node-templates) retains 20,055 animation names and ModelBute node-name candidates. Matching a declared name to a native node does not establish a hit-region transform or a vertex skin binding. Physical texture-copy checks share an exact resource-path index; they remain separate from native skin and pose validation. This snapshot has no channel, skin or pose comparison; all 90 synthetic native checks still pass.

The [99-file other-CFT structure comparison](../../docs/asset-mapping-register.md#other-model-tables) retains 8,628 animation names and five external child candidates. Chaser's inherited texture slots match the parent's serialized layout; that result does not validate skinning or animation playback. The 90 synthetic native checks pass; this snapshot has no channel, vertex-skin or sampled-pose comparison.

The [UGC snapshot](../../docs/asset-mapping-register.md#ugc-assets) retains 1,104 native models and 18,100 animation names, plus independently checked shape slots and corner UVs from 777 text models. It does not apply vertex-skin, channel or pose validation to these resources. The 90 synthetic native checks still pass; existing skin and pose evidence remains unchanged.

The [Nano structure snapshot](../../docs/evidence/nano-family-20261105-structure-validation.tsv) independently verifies 103 complete native files, 6,611 nodes and 12,178 embedded animations. Its [motion comparisons](../../docs/evidence/nano-family-20261105-motion-compatibility.tsv) retain 47 logical model/child relationships across 1,779 physical row pairs. These records do not apply this tool's vertex-skin or sampled-pose validation to those models.

The [AI structure comparison](../../docs/evidence/ai-family-20261105-structure-validation.tsv) independently verifies 704 native models, 27,029 nodes and 23,922 embedded animations. Its [motion pairs](../../docs/evidence/ai-family-20261105-motion-compatibility.tsv) record hierarchy, bind-matrix and child-path relationships; vertex skinning, sampled poses and active physical-copy selection have not been verified for that snapshot.

The [598-file doll/accessory comparison](../../docs/evidence/view-items-20261105-skin-validation.tsv) independently verifies 704 meshes, 1,141,543 vertices, 1,184,262 triangles and 17,799 draw bindings. There are 332 direct and 372 rigid meshes, without corner overrides or unbound vertices. Ninety-three meshes retain finite negative implicit weights down to -1.1920929e-7 from float32 subtraction. The [750-pose comparison](../../docs/evidence/view-items-20261105-pose-validation.tsv) reproduces 20,262 node poses and 1,571,606 points; maximum matrix/vertex differences are 0.000017126/0.000011936. All embedded clips are sampled; external children remain unselected. Large vertex/pose binaries stay local, while [skin hashes](../../docs/evidence/view-items-20261105-skin-meshes.tsv), draw ranges, bone usage and channel metadata remain in the register evidence. These records do not validate continuous playback, retargeting or game attachment transforms.

The focused SwatElite Renewal export and structure audit record texture slots, nodes, sockets and animation metadata, but this model has not been processed by this tool's vertex-skin or sampled-pose checks. Its playback and skinning remain unverified.

The WildWest SP arm now has a complete structure record, but this tool has not inspected its vertex skin or sampled poses. The two missing texture slots, 46 indexed nodes, three sockets and animation metadata are tracked separately; a matching skeleton or animation name does not establish a texture, skin or playback binding.

The 12 focused female GR arm texture exports also point to `Arm_WOMAN_GR`. Their [evidence record](../../docs/evidence/character-arms-20261114-sidefield-exports.tsv) stores texture hashes with the model's node, animation, socket and weight-set summaries. This texture evidence does not add a new skinning or pose comparison; the existing native skin records remain the source for those checks.

The [CharacterType logical arm bindings](../../docs/evidence/character-arms-20261114-logical-bindings.tsv) retain skeleton and animation summaries beside 80 model-slot links. These records do not validate vertex skinning or playback, and the physical DTX copies remain conflicted.

The register also records nine KingsMission target contexts on the AI racing Silver model's verified texture slot 0 and 47 duplicate KingsMission texture columns mapped to their row's confirmed slot. Seven additional CharacterItem and AICharacter mappings reuse slot 0 where numbered texture fields equal their base fields. The target model's five nodes, zero embedded clips and zero sockets remain separate from the external playback check; see the [target evidence](../../docs/evidence/kingsmission-post-end-20261114.tsv), [KingsMission column evidence](../../docs/evidence/kingsmission-duplicate-texture-columns-20261114.tsv) and [additional CFT evidence](../../docs/evidence/cft-duplicate-texture-fields-20261114.tsv). For AICharacter rows 101, 422, 428 and 482, the register now records the matching six-node body/child hierarchy, body sockets and child animation names without claiming vertex skin or playback validation; the DTX slot remains unresolved until the active archive copy is known.

## Check a Blender transfer

Use one native model per output. Use a root containing the model, textures and any declared motion libraries. The exporter finds a compatible library automatically. A second `--model` can select a particular library.

```powershell
dotnet run --project CFRezManager.csproj -c Release -- --export-obj --blender-data --root "<snapshot>" --model Arm_WildWest_SP --output "F:\.Temp\arm.obj"
blender --background --factory-startup --python-exit-code 1 --python tools/NativeSkinCheck/blender_pose_check.py -- "F:\.Temp\arm.obj"
```

Add `--require-textures` before the OBJ path to require a linked rig, weights on every vertex, UVs and a packed base color image on each mesh.

The background check compares evaluated Blender vertices with a separate calculation from the local key transforms, rest matrices and vertex weights. It uses first, middle and last keys. For more than 100 actions it samples the first, middle and last actions in file order. Use a clean fixture with unique mesh and action names.
