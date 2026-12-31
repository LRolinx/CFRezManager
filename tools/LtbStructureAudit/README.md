# LTB structure audit

For a single indexed LTB, [cf-rez](../cf-rez/README.md) provides paged mesh, bone and animation summaries through `model_inspect`. Use `resource_dependencies` to check declared child models before auditing bindings.
Compare each declaration with the child index, selected archive and match rule recorded in `motions.json`.

For [LTB ↔ LTA](../../README.en.md#file-conversion) round trips, audit the original and rebuilt folders separately with `--channels`. Compare node matrices, sockets, blend masks, keyframes and bindings. Channel offsets, compression and payload hashes may change. Compare decoded samples after expanding constant tracks.

[CF Rez Manager](../../README.en.md) · [Archive and search checks](../ArchiveCheck/README.md)

The [model viewer](../../README.en.md#features) automatically plays supported skeletal tracks and selects the first compatible declared motion file in path order. Switching models starts a fresh library search and cancels pending texture updates for the previous model. The preview caches parsed tables per resource root. A shared root name alone does not establish compatibility. The viewer compares mesh names, render styles and UV triangles across base-model copies before reusing a base material for a variant. First-person previews can fill an unassigned slot 3 from the secondary texture paired with slot 2 in a skin script. For an independent body match, slot 2 must have UVs and a single texture stage. For variants, a mode tag identifies a possible base model. The viewer checks each unassigned slot against every copy before reuse. MatineeData aliases identify candidate actors. Each required slot must match all physical copies of that actor. Repeated meshes may use a different scene slot and a three-digit suffix. For merged motion slots, the viewer reconstructs material assignments by mesh name after validating all copies. The decoded slot indices remain unchanged, including when hand and forearm meshes share a slot. Loose models bypass the archive material cache. The list of conflicting texture copies belongs to the resource tree and does not affect the model layout checks. UCC texture fields bind to the numbered slots in the model. An unassigned slot 31 remains visible in the structural data. For numbered scene textures the viewer requires a complete zero- or one-based sequence matching the model’s slots.

The [Blender import](../../README.en.md#import-into-blender) uses the same channel encodings as this audit. Node blend masks in weight-sets.tsv are separate from vertex weights. Blender export looks up declared motion libraries in the selected resource tree and checks the indexed hierarchy and action bindings. Explicitly selected libraries take precedence.


[RF017 texture conflicts across 36 paths and eight archive combinations](../../docs/asset-mapping-register.md#rf017-texture-conflicts)

The missing-texture warning applies to OBJ export. Structure audits can still run with the model alone.

OBJ texture lookup now reads DAT content on demand. This change leaves the standalone structure audit and its input requirements unchanged.

The [cache-model inventory](../../docs/evidence/cft-catalog-20261105-structure-validation.tsv) independently verifies 196 complete native files, 5,866 nodes, 20,055 animations, 1,446 sockets and 392 blend masks. Its 184 external child declarations retain 726 physical candidates; 718 share hierarchies and one shares bind matrices. [ModelBute candidates](../../docs/evidence/cft-catalog-20261105-bone-node-candidates.tsv) compare declared names with these nodes without assigning runtime hit regions. CFT float values are verified separately from the native float32 records. The shared texture resolver groups physical copies, reuses agreed slot layouts, and scopes mapping work to the requested model's related CFT/LTC rows; this does not alter the native structure counts. All 128 structure checks pass; channels, poses and skinning were not inspected for this snapshot.

The [DemonicBeast world model record](../../docs/evidence/demonicbeast-20261114-models.tsv) verifies two nodes, one embedded animation and two sockets in `QV-D.E_DemonicBeast_R.LTB`. The preview selector confirms weapon slot 0; the item selector's mesh-name fallback remains separate. This evidence does not validate animation playback or skin deformation.

The [other-CFT inventory](../../docs/evidence/other-cft-20261105-structure-validation.tsv) independently verifies 99 complete native models, 1,914 nodes, 8,628 animations, 109 sockets and 64 blend masks. Five exact child candidates share their parent's hierarchy; four also share bind matrices. Shark's serialized `Shark_M-motion.LT.ltb` path is retained separately from the different MoveObject CFT reference. One render-style file keeps an error row. Channels, skinning, poses and movement-path DAT decoding are outside this snapshot; all 128 structure checks pass.

The [UGC structure comparison](../../docs/evidence/ugc-20261105-structure-validation.tsv) independently verifies 1,104 complete native files, 2,554 nodes, 18,100 embedded animations, 312 sockets and 38 blend masks. Six external child declarations have 18 saved physical candidates with matching hierarchies; only two match bind matrices. Four render-style files and two legacy smoke-grenade models keep separate error rows. This snapshot does not inspect channels, skinning or poses. [LTA/LTC shape and UV evidence](../../docs/evidence/ugc-20261105-text-model-meshes.tsv) is separate from native structure validation. All 128 structure guards pass.

Run from the repository with the .NET 8 SDK on Windows:

```powershell
dotnet run --project tools/LtbStructureAudit -c Release -- C:\Extracted C:\Reports\LtbStructure
```

The input is an extracted resource directory. The tool reads loose `.ltb` files recursively. If the directory contains a six-column `resource-manifest.tsv` (`archive`, `resource_path`, `size`, `archive_md5`, `sha256`, `extracted_path`), it uses those original source labels and checks each file's stored SHA-256.

The validated layout is native D3D LTB header version 9, model version 25, including an optional LZMA wrapper. Each file is bounded to 128 MiB. Other layouts produce an error row.

## Output

- `models.tsv`: source identity, file hashes, allocation and parsed counts, hierarchy/bind-matrix hashes, parse status and error. Weight-set, child-model and animation-binding counts are appended after the original columns.
- `nodes.tsv`: node index, parent index, name, flags and the serialized global bind matrix.
- `animations.tsv`: per-file animation names, compression types, interpolation times, keyframe counts and final keyframe times. Names repeated in different physical model copies remain separate records.
- `sockets.tsv`: embedded socket names, target node indices and serialized rotation/position/scale values.
- `weight-sets.tsv`: named animation blend masks, node counts and serialized float32 weights in node-index order. These are not vertex skin weights.
- `child-models.tsv`: child index, implicit-self flag, raw declared path and serialized animation-binding count. Index 0 is the containing model and has no path string in the file.
- `animation-bindings.tsv`: child index, binding index, animation name, dimensions and translation. Self bindings also report case-insensitive name-match counts and same-index name equality; external children are not compared with the containing model's animations. These metadata values are separate from bone keyframes.
- `inspection.tsv`: whether animation channels were requested for this run.
- `channels.tsv` and `keyframes.tsv`: channel payloads and event records when `--channels` is present. Normal runs write empty tables and mark channel inspection as unrequested, clearing any records from a previous run in the same output directory.

Matrix, socket, weight and binding vector values are little-endian float32 bytes encoded as hexadecimal. Hierarchy hashes cover node index, parent, name and flags sorted by index. Bind-matrix hashes compare serialized values, so different hashes do not by themselves prove incompatible poses. Duplicate or reordered binding names remain visible in the report; structural completeness does not establish a unique animation association.

`structure-complete` requires the declared node, piece, LOD, weight-set, child-model, animation and socket counts to agree, bounded animation channels, and complete file consumption with at most three zero padding bytes. All detailed tables are emitted only for complete files. Exit code 1 reports rejected files; exit code 2 reports invalid arguments.

The tool inventories animation data without evaluating poses. Matching node hierarchies is evidence for an association; animation playback and retargeting still require validation. OBJ export remains geometry and texture export.

Vertex skin data has a separate [capture check](../NativeSkinCheck/README.md). The PView/arm snapshot verifies 160 LOD0 meshes, 141,464 vertices and 2,395 draw bindings against independent reads. Capture ends after the node hierarchy and therefore does not replace this audit's complete-file checks. Bone/weight decoding alone does not validate rendered deformation.

Pass this tool's completed `--channels` report to the skin tool's `--poses` option for sampled CPU evaluation. It verifies source hashes, indexed nodes and channel payloads before sampling the first/last keys and a selected interval midpoint. The [241-pose evidence](../../docs/evidence/native-pose-20261105-validation.tsv) covers native model-space transforms and vertex positions; blending, external-child selection and game rendering remain unverified.

The [body inventory](../../docs/evidence/character-bodies-20261105-structure-models.tsv) adds 947 complete physical files with 27,776 nodes, 7,502 sockets, 1,894 blend masks and 946 external child declarations. None contains an embedded animation. An [independent reader](../../docs/evidence/character-bodies-20261105-structure-validation.tsv) reproduced every retained value and consumed each file completely. Child paths remain declarations; physical motion selection and playback compatibility are unverified.

The [full CharacterItem inventory](../../docs/evidence/characteritem-all-20261105-structure-models.tsv) covers 2,666 physical LTBs, including earlier accessory samples. It retains 8,600 nodes, 2,666 embedded animations, 109 blend masks, 2,666 self bindings and one socket. The [independent comparison](../../docs/evidence/characteritem-all-20261105-structure-validation.tsv) reproduces all records and complete file consumption. Raw attachment enums remain separate from external bone bindings, and the inventory does not evaluate poses.

The focused Clan Backpack record retains the three node names and separate hierarchy and bind-pose hashes for both gender models, along with one embedded self-bound animation per model. Each has zero serialized sockets; the CFT attachment target does not identify an external bone, and playback remains unverified. Details are in the [slot export record](../../docs/evidence/characteritem-socket-export-20261114.tsv).

The [Nano inventory](../../docs/evidence/nano-family-20261105-structure-models.tsv) records 103 complete native models with 6,611 nodes, 12,178 embedded animations, 333 sockets, 198 blend masks and 49 external child declarations. The [independent reader](../../docs/evidence/nano-family-20261105-structure-validation.tsv) reproduces every retained value and complete file consumption. Four additional LTB-extension resources are declared render styles with another header and correctly produce no model details. The [1,779 motion pairs](../../docs/evidence/nano-family-20261105-motion-compatibility.tsv) retain hierarchy, bind-matrix and relative child-path comparisons without selecting a physical version or proving playback.

The [AI inventory](../../docs/evidence/ai-family-20261105-structure-models.tsv) adds 704 complete native models, with 27,029 nodes, 23,922 embedded animations, 1,421 sockets, 1,405 blend masks and 383 external child declarations. The [independent reader](../../docs/evidence/ai-family-20261105-structure-validation.tsv) reproduces all saved values and complete file consumption. Three LTB-extension render styles correctly emit no model details. The [340 logical model/child relationships](../../docs/evidence/ai-family-20261105-motion-compatibility.tsv) retain physical-pair comparisons, while absent child files remain separate declarations.

The [doll/accessory inventory](../../docs/evidence/view-items-20261105-structure-models.tsv) records 598 complete native files and all 178 declared animation-child dependencies. It retains 12,837 nodes, 426 embedded animations, 262 sockets and 280 blend masks. Independent [structure](../../docs/evidence/view-items-20261105-structure-validation.tsv) and [channel](../../docs/evidence/view-items-20261105-channel-validation.tsv) readers reproduce every saved value, all 14,212 channels and 39,203 keyframes/events. Three render styles emit no native model details. The [child comparisons](../../docs/evidence/view-items-20261105-child-compatibility.tsv) keep hierarchy and bind-matrix differences separate from playback and attachment claims.

## Channel inspection

```powershell
dotnet run --project tools/LtbStructureAudit -c Release -- C:\Extracted C:\Reports\LtbStructure --channels
```

`channels.tsv` records each node's position/rotation payload offset in the decoded LTB, byte count, SHA-256, sample count, encoding and first/last decoded values as float32 hexadecimal. It follows serialized hierarchy traversal, retaining each node's actual index. Uncompressed channels store all positions followed by all quaternions. The four supported encodings are uncompressed, full-float relevant channels, signed int16 positions/rotations, and full-float positions with int16 rotations. Int16 positions divide by 16; quaternion components divide by 32767, without clamping or normalization.

Zero compressed samples retain a default zero position or identity quaternion. One sample is constant; larger channels must contain one sample per keyframe. Partial channels without a validated frame binding are rejected. Float samples must be finite. Vertex-animation payloads remain separate records with their frame-list bytes and hashes.

`keyframes.tsv` retains each key index, time in milliseconds and raw event bytes in `event_cp949_hex`. The text column is a CP949 interpretation with display control characters replaced by spaces; the hexadecimal column preserves the original bytes. All detailed rows require a complete file parse. A structure-only run bounds the payloads but does not perform these sample checks.

The [PView snapshot](../../docs/evidence/pview-motion-20261105-channel-validation.tsv) independently verifies 13,088 channels and 2,318 keys from 37 files. The two `PV-HuluXiongdi.ltb` copies have identical transform channels but [different sound-event timing](../../docs/evidence/pview-motion-20261105-event-differences.tsv). Sixteen variants explicitly reference their base PView; their [child candidates](../../docs/evidence/pview-motion-20261105-child-candidates.tsv) keep hierarchy and bind-matrix comparisons separate.

CharacterType arm selection has a separate [context check](../CharacterArmCheck/README.md): side-qualified row, identity and RecordId selectors must retain their own skins when several characters or sides share an arm model. Structure completeness alone does not verify that skin selection.

The [arm inventory](../../docs/evidence/character-arms-20261105-structure-models.tsv) covers 704 complete physical files, with 32,384 nodes, 704 embedded animations and 1,913 sockets. Each has a 46-node hierarchy, one blend mask, one implicit self child and one animation binding. No external child is serialized in these files. The [raw CFT fields](../../docs/evidence/character-arms-20261105-raw-fields.tsv) preserve row-level body-child references separately; they do not prove arm animation playback.

The focused `Arm_SwatElite_Renewal_GR.LTB` audit adds a related legacy arm model, not a direct CharacterType model path. It records 46 nodes, three sockets and one four-key embedded animation; its self binding matches, but playback has not been verified. See the [structure summary](../../docs/evidence/swat-elite-renewal-20261114-structure-models.tsv), [nodes](../../docs/evidence/swat-elite-renewal-20261114-nodes.tsv), [sockets](../../docs/evidence/swat-elite-renewal-20261114-sockets.tsv) and [animation table](../../docs/evidence/swat-elite-renewal-20261114-animations.tsv).

`Arm_WildWest_SP.LTB` is another fully parsed related model, not a CFT texture binding. It has 46 nodes, three sockets and one four-key animation; the self-binding name/index match. The [saved structure tables](../../docs/evidence/wildwest-sp-20261114-structure-models.tsv) retain all node, socket, blend-weight, child and animation-binding values. Playback remains unverified.

For CFT source fields referenced by the mapping records, v1.2.7 opens the complete decoded table as a grid with row numbers, numeric sorting and a frozen `RecordId` column. Export XLSX from that window or with `--export-cft-xlsx --input <file.cft> --output <file.xlsx>`. Preview sorting does not change the exported source order. The workbook's `RecordId` column is the serialized identifier, not a zero-based row index.

The FireAim snapshot records 17 complete physical LTB files. Checks using a truncated file, invalid node count, unsupported version and unexpected trailing bytes reject all four altered files and emit detailed rows only for the valid control.

The CharacterItem base-field snapshot records 272 complete physical LTB files, including related models. Each contains two nodes, one embedded animation and no embedded socket. The [mapping register guide](../../docs/asset-mapping-register.md) links their source hashes, 544 node records, 272 animation records, texture-copy checks and export results.

The CharacterItem side snapshot adds a separate inventory of 91 physical files, which can overlap the base snapshot. It records 182 nodes, 91 embedded animations and one socket: `Effect` on node 1 of `Models/WAVE/ETC/IFF_Shoulder.LTB`. The [node](../../docs/evidence/characteritem-side-20261105-structure-nodes.tsv), [animation](../../docs/evidence/characteritem-side-20261105-structure-animations.tsv) and [socket](../../docs/evidence/characteritem-side-20261105-structure-sockets.tsv) tables retain every parsed entry. The [raw CFT fields](../../docs/evidence/characteritem-side-20261105-raw-fields.tsv) cover 140 rows; target-type enums do not establish external socket bindings. v1.2.8 also keeps GR/BL mapping contexts separate when their model paths are identical.

v1.2.9 preserves these structure records while rejecting conflicting texture copies during export. The [texture-copy inventory](../../docs/evidence/texture-copy-20261105-variants.tsv) records the six affected physical DTX files; the [copy-check tool](../TextureCopyCheck/README.md) tests pixel equivalence and fallback behavior separately from model structure parsing.

The [combined association snapshot](../../docs/evidence/ltb-associations-20261105-models.tsv) deduplicates the three inventories into 373 physical files. It preserves 376 child entries, 8,867 animation bindings and 17 blend-weight sets. The three FireAim body files explicitly name `M-motion_blue.ltb` as an external child with zero serialized binding overrides. Their arm files have no external child. All prior structure rows and all newly recorded binary values passed independent comparison; physical motion-version selection and playback remain unverified.

## Structure checks

```powershell
.\tools\LtbStructureAudit\Check.ps1
```

The script builds the tool into a unique directory under `artifacts/ltb-structure-check/`, creates 26 synthetic files without game resources and runs 128 assertions. The original 40 checks cover child declarations and bindings. Additional cases cover all four channel encodings, zero/default channels, vertex payloads, raw events, swapped node indices, exact payload hashes, partial channels, non-finite samples and stale-output clearing. Invalid fixtures produce summary errors without detailed rows. Successful checks exit with code 0 even though the rejection fixtures intentionally return code 1 from the audit tool. Results default to `artifacts/ltb-structure-check/results.tsv`; `-Output <report.tsv>` changes that path. `-ToolDll <LtbStructureAudit.dll>` uses an existing build. The release workflow runs the checks before packaging.

## Motion comparison

`CompareMotion.ps1` compares explicit pairs using complete `models.tsv` and `nodes.tsv` records. The pair input needs `parent_source` and `motion_source` columns; it may also be the output file, because all input is read before writing. The script rejects missing model/node records and duplicate node indices.

```powershell
.\tools\LtbStructureAudit\CompareMotion.ps1 `
  -Models docs\evidence\fireaim-marker-20261105-structure-models.tsv `
  -Nodes docs\evidence\fireaim-marker-20261105-skeleton-nodes.tsv `
  -Pairs docs\evidence\fireaim-marker-20261105-motion-compatibility.tsv `
  -Output C:\Reports\motion-compatibility.tsv
```

The output includes name overlap, non-root matches, duplicate names and hierarchy/bind-matrix equality. `has_shared_node_names` means only that at least one node name overlaps. It does not establish a valid animation binding. The FireAim arms share `Scene Root` alone; none of their non-root names match the motion source.

Character arm mapping evidence now includes a [logical slot summary](../../docs/evidence/character-arms-20261114-logical-bindings.tsv) for 22 models, with node counts, hierarchy and bind-pose hashes, sockets, blend masks and animation metadata. The underlying node and animation records remain in their separate tables; this summary does not verify playback or skinning.

The [focused side-field export record](../../docs/evidence/character-arms-20261114-sidefield-exports.tsv) tracks 12 female GR contexts that export arm slot 1 from a shared DTX path. It retains the three physical `Arm_WOMAN_GR` model copies and their 46-node hierarchy, bind-pose variants, animation metadata, sockets and `BaseTracker` weight set. Animation playback, skin deformation and attachment behavior remain unverified by this texture export.

The KingsMission post-END records reuse a five-node AI racing target model with zero embedded clips, sockets and animation bindings. Its DTX slot-0 export is confirmed; the CFT's external playback behavior is not. Forty-seven repeated texture columns also reuse their matching exported slot. Seven more role-specific mappings reuse slot 0 where CharacterItem and AICharacter rows repeat a texture field. See the [target mapping](../../docs/evidence/kingsmission-post-end-20261114.tsv), [KingsMission duplicate-field evidence](../../docs/evidence/kingsmission-duplicate-texture-columns-20261114.tsv) and [additional CFT evidence](../../docs/evidence/cft-duplicate-texture-fields-20261114.tsv). AICharacter rows 101, 422, 428 and 482 also retain an unresolved six-node body/child skeleton match and two child animation clips; the physical DTX copy and playback selection remain unverified in the [mapping register note](../../docs/asset-mapping-register.md#ai-transport-duplicate-texture-fields).
