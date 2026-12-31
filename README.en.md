# CF Rez Manager

Batch model and character skin export for Unity are documented in [docs/character-batch.md](docs/character-batch.md).

[简体中文](README.md) · [Download for Windows x64](https://github.com/LRolinx/CFRezManager/releases/latest)

CF Rez Manager lets you browse, search, extract and repack LithTech and CrossFire REZ archives. It also opens loose files in extracted folders.

The optional [cf-rez MCP server](tools/cf-rez/README.md) provides 12 tools for archive searches, previews, table queries, dependency checks, version comparisons, extraction, model export and format conversion. The [agent setup guide](tools/cf-rez/AI.md) includes installation, verification and example calls.

Server 0.3.0 links compatible declared motion libraries during model export. Search `MI unskinned .ltb` for likely base variants of early melee items. Check the texture and model before relying on the filename.

```powershell
.\tools\cf-rez\install.ps1 -ResourceRoot 'D:\Games\CF\rez'
```

Merge the generated entry from `tools\cf-rez\bin\installed\mcp.json` or `mcp.toml` into your client settings. Set `-ExportDir` for extraction, export and conversion. Use `-BaselineRoot` to compare against an older resource directory. Both are optional.

## v1.4.0 Highlights

- Batch convert between LTC and CSV, LTC and LTA, or LTA and LTB. The converter reads back each generated v25 LTB to validate it.
- Model previews use Direct3D 11 skinning. Blender exports use the preview textures and link compatible external arm animations.
- Fixed interrupted REZ rescans and searches. Reduced memory use during packing, extraction and BANK previews.

## Features

- Search across archives, preview images and animated sprites, and play audio and individual FMOD BANK tracks.
- Inspect CFT tables and export them to XLSX. Extract original files or convert supported textures to PNG.
- Preview 3D models and maps. Export models as OBJ with materials and available textures.
- LTB previews load textures across REZ archives in the background and reuse the resource tree’s configuration index, recently decoded images and texture assignments for up to 64 archive models as you switch models. Click Textures or the archive name to switch skins, hands and arms, or physical copies. Switching between copies reuses the list of archives with different images. Scene and character previews use consecutively numbered textures from matching folders. Supported cutscenes can reuse one actor’s materials across multiple instances in a scene. Motion previews can restore separate materials for merged slots when mesh names, render styles and UV triangles agree across all base copies. First-person models can have separate arm and body selectors. Switching a skin also loads its paired secondary texture when the skin script declares one. Alternate modes can reuse matching texture slots from the same skin and faction. Named hand and forearm meshes can use distinct textures even when they share a material slot. Body textures can load independently of arm bindings. Use Texture options to switch between candidate materials. Unmatched parts retain solid colors.
- Play skeletal animations on supported LTB models. The viewer loads the first compatible motion library. Use the timeline to scrub, the arrows to switch clips and the buttons beside Reset to switch models.
- Send models to Blender with supported skeletons, skin weights and animations.

![Main window](assets/readme/image.png)
![Preview window](assets/readme/image-1.png)
![blender](assets/readme/image-3.png)

## Requirements

- Windows x64. The release package includes the .NET runtime.
- Building from source requires the .NET 8 SDK.
- Blender 4.0 or later is optional for model import.

## How to run

1. Download the Windows x64 ZIP from [Releases](https://github.com/LRolinx/CFRezManager/releases/latest), extract the entire archive and run `CFRezManager.exe`.
2. Select a folder containing REZ archives or loose files. For models that use textures or animations from other archives, select the game root folder.
3. Double-click a file to preview it. Right-click a selection to export files or send models to Blender.

### File conversion

Double-click `CFRezConverter.cmd` beside the executable to open the converter on its own. In the manager, click **Convert** or right-click selected files, folders or REZ archives and choose **Convert**. To preload paths, run `CFRezManager.exe --converter "D:\Input" "D:\model.ltb"`.

Drop files or folders, choose an output folder and click **Convert**. Automatic mode sends LTC to CSV. Choose **LTC → LTA** to extract the original text. A specific conversion skips unrelated inputs. The input limit is 128 MiB per file. Duplicate names get a number. Cancelling finishes the current file. Hover over a result for its full path or error.

| Input | Output | Details |
| --- | --- | --- |
| LTC | CSV, LTA | Editable fields in CSV or the original decoded bytes in LTA |
| CSV, LTA | LTC | CrossFire or standard LithTech. Automatic mode uses the CSV storage field when present and otherwise defaults to CrossFire |
| LTB | LTA | Export D3D v9 model version 25 meshes and motion libraries to editable text |
| LTA | LTB | Compile a v25 model and validate the result by reopening it. Supports rigid parts and up to four bone influences per vertex |
| CFT | XLSX | Spreadsheet export |
| DTX, DDS, TGA, image BIN | PNG | First frame for multi-frame images |

**Editing LTC settings** works one source line per CSV row. Edit `Key` and `Value`, keeping string quotes, row order, other columns and first-row encoding information intact. Import columns as text and save as UTF-8 CSV. For characters outside the original code page, change the first record's `Encoding` to `UTF-8`. Ordinary comma-separated tables are compressed as supplied without inferring a game configuration schema.

**Choose the LTA output** in the Conversion menu. Automatic mode uses **LTA → LTC** to compress the text as supplied. Choose **LTA → LTB** to compile an `lt-model-0` model or a legacy file with separate shape and hierarchy sections. Configuration files, worlds and render styles are not models.

**Model conversion** supports bone hierarchies, bind matrices, skin weights, skeletal tracks, key events, animation masks, sockets, oriented boxes, child references and bindings. Meshes can retain multiple LODs, normals, up to four UV sets, vertex colors, tangent frames, texture slots, render style indices and priority. Keep the external textures and motion libraries with the model.

LTB strings use CP949. Recompilation repacks vertex streams, splits UV or skin seams and writes floating-point animation channels. File sizes can change. Vertex animation is unsupported. Keep the source until you have checked materials and playback in the target engine.

### Search and extraction

Separate keywords with spaces to match archive names, folders and filenames together. Search ignores case and runs in the background. Typing again or clearing the field cancels the previous query. The status bar shows how many archives could not be read. Once a locked archive becomes available, open it again or reselect the folder. Reselect the folder after replacing a REZ file at the same path.

Packing and extraction reuse buffers. The app prepares batch extraction lists in the background and reads large FMOD BANK files in stages, adding tracks as they become available.

See the [archive and search regression checks](tools/ArchiveCheck/README.md) for a local test run.

### Model preview and textures

The viewer keeps all decoded triangles and material slots. Hover over **Reset** to see the renderer and graphics adapter. With Direct3D 11 and DirectComposition, the GPU retains the active meshes and textures. Playback updates bone and camera data and presents frames directly to the compositor. Loading a model or changing a texture still requires an upload. The viewer falls back to WPF if the device is unavailable or the skeleton exceeds 1,024 nodes.

The top bar counts unmatched parts. Open **Textures**, **Texture options** or the archive name, then choose **Assign texture to mesh** to load a local DTX, DDS, TGA or PNG for a part with UVs. **Restore automatic textures** clears all manual assignments. Switching models clears them as well. These choices leave source files and export settings unchanged.

### Import into Blender

Right-click a model and expand the **Blender** submenu.

LTB exports use the default skin, arm textures and archive source from the preview. Temporary selections and manual texture assignments stay in the viewer. New windows show textures immediately. Importing into an existing scene keeps its shading settings. Switch to Material Preview to see the textures.

For external actions, the exporter checks the declared library paths, bone hierarchy and action bindings. An explicitly selected library takes priority. Select a rig or skinned mesh, press **N** and open **CF Rez**. Click the action name to switch clips. The panel lists any unlinked libraries.

- **Import in New Window** starts Blender and imports the selection. Choose `blender.exe` the first time. Hold Shift while clicking this command to choose a different version.
- **Send to Add-on** prepares the selection without opening a window. Install and enable [Blender/cf_rez_import.py](Blender/cf_rez_import.py) in Blender. In Object Mode, choose **File → Import → CF Rez Manager** to append the latest selection to the current scene.

### Run from source

Open PowerShell in the repository root and run

```powershell
dotnet run --project .\CFRezManager.csproj -c Release
```

## Directory structure

```text
CFRezManager/
├── App/                   Startup, settings and localization
├── Archives/              REZ reader and writer
├── Blender/               Blender add-on
├── Commands/              Command-line tools
├── Decoders/              Resource decoders
├── Explorer/              Resource browser and thumbnail cache
├── Preview/               Preview windows
├── UI/                    Main window and controls
├── assets/                Icons and images
├── docs/                  Reference documentation
├── tools/                 Tests and utilities
├── CFRezManager.csproj    .NET project
└── CFRezManager.sln       Visual Studio solution
```

## Map OBJ export

The command-line exporter accepts LithTech DAT worlds. Use an exact resource path to avoid matching files with the same name.

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-obj --source-root "<resource directory>" --model "rf022/TRANSPORTSHIP.DAT" --native-coordinates --texture-root "rf013" --output "<output directory>\ShipWorld.obj"
```

`--native-coordinates` preserves the source coordinate system and scale. The default export remains centered and scaled for Blender. It cannot be combined with `--blender-data`. For DAT worlds, `--texture-root` prefixes texture references with a resource path such as an archive name. Textures can reside in several archives. Unresolved references appear in the export report.

World sections are compacted to their referenced vertices. OBJ does not include world lighting data or dynamic object behavior.

## Original world and texture export

World sprite references export all DTX frames and the frame rate. Use
`--allow-missing-textures` to emit a magenta checkerboard for missing resources and record their paths in `world.json`. Missing textures stop the export by default.

To extract all catalogued v85 worlds for offline inspection, use
`--extract-world-catalog --texture-archives "<REZ directory>" --output "D:\\.Temp\\cf-world-catalog-data"`.
Files are named by map ID.

Export a world and its referenced textures for Unity in one operation. Textures are matched by full resource path across REZ archives. A unique path differing only in underscores is accepted when the exact path is absent and recorded as `resolvedSource`. Conflicting copies stop the export. The bundle includes source and hash manifests.

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-world-bundle --archive "<archive.rez>" --resource "TRANSPORTSHIP.DAT" --texture-archives "<REZ directory>" --output "<data directory>" --world-file ShipWorld.dat --texture-output "<texture directory>" --asset-root "Assets/_Project/Art/Maps/Ship/WorldTextures"
```

Use `--search-rez-resource --texture-archives "<REZ directory>" --query "name1;name2" --output "<report.json>"` to search archives. The UCFS reconstruction script is documented in `Tools/ShipMap/README.md` in that project.

World bundle exports, client effect exports, and resource searches accept multiple semicolon-separated directories in `--texture-archives`. Exports report conflicting copies of the same resource. The world DAT still comes from `--archive`.

World surface passes 8 and 9 retain the secondary field in the surface report. Only secondary fields ending in `.dtx` are exported as textures.

Surface fields are decoded as UTF-8, with GBK and Latin-1 fallbacks for non-ASCII text.

Use `--verify-world-textures` to compare source DTX files with project PNGs. The JSON manifest is an array of entries containing `source`, optional `resolvedSource`, `sha256`, `archive`, and project-relative `texture`. The command checks source hashes and decoded BGRA pixels and writes a JSON report. It uses the exporter's DTX decoder, so it cannot independently validate the decoder.

When directories contain archives with the same filename, verification selects the resource by path and recorded SHA-256.

Add `--raw-output "D:\.Temp\world-dtx"` to export source DTX files by SHA-256 for independent decoding.

SPR entries can include `frames` and `frameRate`. The command checks the source SPR hash, frame rate, frame order, and each PNG. Sprite reports include `frameSources` mapping PNGs to source DTX hashes.

~~~powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --verify-world-textures --texture-archives "<REZ directory>" --manifest "D:\.Temp\textures.json" --project "<Unity project directory>" --output "D:\.Temp\texture-audit.json"
~~~

Use `--extract-rez-resource --archive "<archive.rez>" --resource "<full path>" --output "<file>"` to extract stored bytes. Export client effects separately with

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-client-fx --texture-archives "<REZ directory>" --query "Around_Water;Zforce_Heli" --output "<data directory>\client-fx.json" --asset-root "Assets/_Project/Art/Maps/Ship/Effects" --texture-output "<texture directory>"
```

The exporter reads FXF models, sprites, curves and resource references and decodes sprite frames. It exports basic LTBModel, Sprite, particle, model particle, dynamic light, lens flare, camera jitter and nonvisual node data. JSON includes direction, dimensions and source properties for scene conversion. Model particles retain three-axis angular velocity, with invalid vectors reported as limitations. World bundles list DAT effect references in `world.json`.

Compressed FXF files are decoded on read. Source hashes still describe the original bytes. Use `--export-client-fx-batch --texture-archives "<REZ directory>" --manifest "<batch.json>"` to reuse one decoded catalog. Each manifest entry supplies `query`, `output`, `assetRoot` and `textureOutput`. World texture candidates can be supplied with `--world-texture-aliases`, including their SHA-256 and evidence. Native paths take precedence.

Splat behavior is reported as a limitation only when the percentage is nonzero and a splat effect name is present.

Camera jitter retains the starting time offset, randomization flag and update interval. Nonzero offsets for other element types remain reported as limitations.

Model particles retain per-mesh texture slots and skin resources. Multiple texture stages and unresolved bindings are reported as limitations.

Use `--resource-aliases <JSON>` to supply sources for missing DTX or SPR files. Each entry in `aliases` contains `requested`, `source`, `sha256` and `evidence`. Original paths take priority. The exporter checks the source hash, records substitutions in `resourceAliases` and marks affected effects incomplete.

Missing or unsupported effects fail by default. Use `--allow-missing` to export available elements. `missingEffects` lists incomplete effects and `missingResources` lists missing paths. Each effect includes `complete` and `limitations` fields, while `unsupported` retains source elements and properties. To inspect definitions separately

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --inspect-client-fx --texture-archives "<REZ directory>" --query "Effect1;Effect2" --output "<report.json>"
```

Export the full DAT to retain world model origins, UVs and lighting data for scene reconstruction.

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-world-data --archive "<archive.rez>" --resource "TRANSPORTSHIP.DAT" --output "<output directory>\ShipWorld.dat"
dotnet run --project .\CFRezManager.csproj -c Release -- --export-world-texture --archive "<archive.rez>" --resource "map7/transportship/tship_035.dtx" --output "<output directory>\tship_035.png"
```

Textures are read by their full archive path. Existing output files are overwritten.

## Star History

<a href="https://www.star-history.com/#LRolinx/CFRezManager&amp;Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=LRolinx/CFRezManager&amp;type=Date&amp;theme=dark">
    <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=LRolinx/CFRezManager&amp;type=Date">
    <img alt="CFRezManager Star History" src="https://api.star-history.com/svg?repos=LRolinx/CFRezManager&amp;type=Date">
  </picture>
</a>
