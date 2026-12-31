# CF Rez Manager

[English](README.en.md) · [下载 Windows x64 版](https://github.com/LRolinx/CFRezManager/releases/latest)

CF Rez Manager 用于浏览、搜索、解包和重新打包 LithTech / CrossFire 的 REZ 资源包，也能直接打开已解包目录中的散文件。

角色、皮肤变体和道具批量导出到 Unity 的命令见 [批量模型导出](docs/character-batch.md)。

开发者可单独安装 [cf-rez MCP 服务](tools/cf-rez/README.md)。12 个工具支持跨包搜索、预览、查表、依赖分析、版本对比、文件提取、模型导出和格式转换。另有[给 AI 的安装和使用说明](tools/cf-rez/AI.md)。

服务 0.3.0 导出模型时会自动关联兼容的外部动作库。查找早期近战道具可搜 `MI 无皮肤 .ltb`，再按角色、阵营和贴图确认外观。

## v1.4.0 更新

- 新增批量格式转换窗口，支持 LTC 与 CSV、LTA 互转，以及 LTA 与 LTB 双向转换。生成的 v25 LTB 会重新读入校验。
- 模型预览使用 Direct3D 11 蒙皮。Blender 导出沿用预览贴图，并关联兼容的外部手臂动作库。
- 修复 REZ 重扫和搜索中断，降低打包、解包与 BANK 预览的内存占用。

## 能做什么

- 跨包搜索资源，预览图片和 SPR 动画，播放音频与 FMOD BANK 中的单条音轨。
- 查看 CFT 表格并导出 XLSX，提取原始文件，或将支持的贴图转换为 PNG。
- 预览三维模型和地图，导出 OBJ 模型、材质和可用贴图。
- 预览 LTB 时，程序在后台跨 REZ 包查找贴图。切换模型时会复用当前资源树的配置索引、近期解码的图像和最近 64 个包内模型的贴图匹配结果。点击顶部「贴图」或包名可切换模型外观、手臂贴图和同名资源的来源。重复切换来源时会复用已比较过的贴图列表。场景和角色模型支持连续编号贴图。部分过场动画支持为重复出现的角色匹配同一套贴图。动画模型即使合并了材质槽，也能在网格名称、渲染样式和 UV 一致时按部件复用基础模型贴图。第一人称模型支持分别切换手臂和主体外观。切换外观时可同时加载配置中配对的主贴图和次级贴图。切换形态的模型可复用同款外观中 UV 一致的材质。手和前臂共用材质槽时，可按网格名分别贴图。即使手臂未匹配，主体也能单独加载同名贴图。可选材质显示在「候选贴图」中。未匹配的部位保留纯色。
- 播放支持的 LTB 骨骼动画。预览时自动绑定第一份兼容的动作库，可拖动时间轴，用下拉框两侧的箭头切换动作，用 Reset 旁的按钮切换模型。
- 将模型导入 Blender，支持导入兼容模型的骨架、蒙皮权重和动画。

![主界面](assets/readme/image.png)
![预览界面](assets/readme/image-1.png)
![blender](assets/readme/image-3.png)

## 环境要求

- Windows x64。发布包已包含 .NET 运行环境。
- 从源码运行需要安装 .NET 8 SDK。
- 导入 Blender 时需要 Blender 4.0 或更高版本。

## 如何运行

1. 从 [Releases](https://github.com/LRolinx/CFRezManager/releases/latest) 下载 Windows x64 压缩包，完整解压后运行 `CFRezManager.exe`。
2. 选择包含 REZ 包或散文件的目录。如果模型的贴图或动作分散在多个包中，选择游戏根目录。
3. 双击文件预览，右键选中的资源可导出文件或将模型发送到 Blender。

### 格式转换

双击程序目录里的 `CFRezConverter.cmd` 可单独打开转换窗口。也可以点击主窗口的 **格式转换**，或在资源列表中选中文件、文件夹或 REZ 包，右键选择 **格式转换**。命令行支持 `CFRezManager.exe --converter "D:\输入目录" "D:\模型.ltb"`。

拖入文件或文件夹，选择输出目录后点击 **开始转换**。自动匹配时，LTC 默认转 CSV。要直接解出文本，选择 **LTC → LTA**。指定转换方式后，其他格式会跳过。单个输入上限为 128 MiB。重名文件自动编号，取消时会先完成当前文件。悬停在结果上可查看完整路径或错误。

| 输入 | 输出 | 说明 |
| --- | --- | --- |
| LTC | CSV、LTA | CSV 可编辑配置字段，LTA 保留解出的原始文本字节 |
| CSV、LTA | LTC | 可选 CrossFire 或标准 LithTech。自动模式优先沿用 CSV 中的格式，其他输入默认用 CrossFire |
| LTB | LTA | 将 D3D v9、模型版本 25 的模型或骨骼动作库导出为可编辑文本 |
| LTA | LTB | 将模型文本编译成 v25 模型并重新读入校验，支持刚体和每顶点最多 4 个骨骼影响 |
| CFT | XLSX | 导出表格 |
| DTX、DDS、TGA、图片 BIN | PNG | 多帧图片取首帧 |

**编辑 LTC 配置**时，每一行对应原文的一行。编辑 `Key` 和 `Value`，保留字符串引号、行序、其余列和首行的编码信息。建议按文本列导入，保存为 UTF-8 CSV。超出原编码字符集时，可把第一条记录的 `Encoding` 改为 `UTF-8`。普通逗号分隔表格会按原始字节压入 LTC，程序不会推断游戏配置结构。

**同一份 LTA 可以有两种输出。** 自动匹配默认走 **LTA → LTC**，压缩原文。要生成二进制模型，请在「转换方式」中选择 **LTA → LTB**。模型支持 `lt-model-0` 和旧版分段写法。配置、地图和渲染样式不能当作模型编译。

**模型往返**支持骨架层级、绑定矩阵、蒙皮、骨骼动画、事件、动作权重集、插槽、包围盒、子模型引用及绑定。网格可保留多个 LOD、法线、最多四套 UV、顶点色、切线、材质槽、渲染样式索引和优先级。贴图和外部动作库仍需单独保留。

LTB 字符串采用 CP949。写回时会重排顶点流，在 UV 或权重接缝处拆点，使用浮点动画通道，文件大小可能变化。暂不支持逐顶点动画。请保留源文件，在目标引擎中检查材质和动作后再替换。

### 搜索与解包

用空格分隔多个关键词，可以同时匹配包名、目录和文件名。搜索忽略大小写，在后台运行。继续输入或清空搜索框会取消上一次查询。某个包暂时无法读取时，状态栏会显示跳过的包数。解除文件占用后，可重新打开该包或重新选择目录。替换同名 REZ 后也请重新选择目录。

打包和解包会复用读写缓冲区。批量解包时，程序在后台整理文件列表。预览大型 FMOD BANK 时，程序分段读取音频，音轨列表随读取进度更新。

开发者可运行[归档与搜索回归检查](tools/ArchiveCheck/README.md)。

### 模型预览与贴图

预览窗口保留全部已解码的三角面和材质槽。把鼠标停在 **Reset** 上可查看渲染方式和显卡名称。支持 Direct3D 11 和 DirectComposition 时，顶点和贴图首次加载后留在显存中，播放动画只更新骨骼和视图参数，画面直接提交给系统合成器。首次加载、切换模型或更换贴图仍需上传数据。设备不可用或骨架超过 1024 个节点时自动切换到 WPF。

顶部显示未匹配的部件数量。展开 **贴图**、**候选贴图** 或包名，选择 **为部件选择贴图**，可为带 UV 的部件指定本地 DTX、DDS、TGA 或 PNG。选择 **恢复自动匹配** 可撤销全部手动指定。切换模型会清除手动选择，原文件和导出设置保持不变。

### 导入 Blender

右键模型，展开 **Blender** 子菜单，选择导入方式。

- **在新窗口中导入** 会启动 Blender 并导入模型。首次使用时选择 `blender.exe`。如需更换版本，按住 Shift 点击此项。
- **发送到插件** 只准备模型，不会打开新窗口。在 Blender 中安装并启用 [Blender/cf_rez_import.py](Blender/cf_rez_import.py) 后，切换到物体模式，选择 **文件 → 导入 → CF Rez Manager**，将最近发送的模型追加到当前场景。

导出 LTB 时，程序使用预览的默认外观、手臂和贴图来源。预览窗口中临时切换的外观或手动指定的贴图不会随导出保存。新窗口直接显示贴图。追加到已有场景时保留当前视图，如需查看贴图可切换到「材质预览」。

如果动作保存在单独的文件里，程序会按模型声明查找骨架和动作绑定兼容的动作库。一起选中的动作库优先。选中骨架或蒙皮网格，按 **N** 打开 **CF Rez** 面板，点击动作名切换动作，按空格播放。未能关联的动作库会列在面板中。

### 从源码运行

在项目根目录打开 PowerShell，执行以下命令。

```powershell
dotnet run --project .\CFRezManager.csproj -c Release
```

## 目录结构

```text
CFRezManager/
├── App/                   程序启动、设置和本地化
├── Archives/              REZ 读写
├── Blender/               Blender 插件
├── Commands/              命令行工具
├── Decoders/              资源解码器
├── Explorer/              资源浏览和缩略图缓存
├── Preview/               预览窗口
├── UI/                    主窗口和界面控件
├── assets/                图标与图片
├── docs/                  参考文档
├── tools/                 测试与辅助工具
├── CFRezManager.csproj    .NET 项目文件
└── CFRezManager.sln       Visual Studio 解决方案
```

## 地图 OBJ 导出

命令行可从资源目录导出 LithTech DAT 地图。指定精确的资源路径可以避免同名文件匹配。

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-obj --source-root "<资源目录>" --model "rf022/TRANSPORTSHIP.DAT" --native-coordinates --texture-root "rf013" --output "<输出目录>\ShipWorld.obj"
```

`--native-coordinates` 保留原始坐标和比例。默认导出仍会居中并缩放至适合 Blender 的尺寸。此参数不能与 `--blender-data` 同用。`--texture-root` 为 DAT 中的贴图引用添加资源路径前缀，可用于指定 REZ 包。不同贴图可能来自不同包，未解析的引用记录在导出报告中。

地图导出按区块压缩顶点并保留有效三角面。DAT 的光照信息和动态对象行为不会写入 OBJ。

## 原始世界与贴图导出

使用世界清单命令扫描 REZ 中的 LithTech v85 DAT，输出资源路径、来源包、解压后 SHA-256 和出生点数量。

~~~powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-world-catalog --texture-archives "<REZ目录>" --output "<地图清单.csv>"
~~~

清单包含训练、人机和其他世界资源。命令检查世界头和对象表，尚未逐个验证渲染数据或联机可用性。

需要离线检查全部世界时，可按地图 ID 解压 DAT。输出目录中的文件名为地图 ID。

~~~powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --extract-world-catalog --texture-archives "<REZ目录>" --output "D:\.Temp\cf-world-catalog-data"
~~~

Unity 场景重建可一次导出原始世界和所有引用贴图。贴图优先按完整路径跨 REZ 包匹配。缺少精确路径时，允许唯一的下划线差异路径，实际来源记在 `resolvedSource`。内容冲突时停止。输出包含来源和哈希清单。

世界表面引用 SPR 时会导出其全部 DTX 帧和帧率。使用 `--allow-missing-textures` 可为缺失资源生成紫黑棋盘，并在 `world.json` 的 `missingTextures` 中记录路径。默认遇到缺失贴图时停止。

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-world-bundle --archive "<archive.rez>" --resource "TRANSPORTSHIP.DAT" --texture-archives "<REZ目录>" --output "<数据目录>" --world-file ShipWorld.dat --texture-output "<贴图目录>" --asset-root "Assets/_Project/Art/Maps/Ship/WorldTextures"
```

使用 `--search-rez-resource --texture-archives "<REZ目录>" --query "名称1;名称2" --output "<报告.json>"` 查询包内资源。Unity 的重建脚本和配置见 UCFS 项目的 `Tools/ShipMap/README.md`。

世界表面编号 8、9 的第二字段会保留在表面报告中。仅以 `.dtx` 结尾的第二字段会作为贴图资源导出。

表面字段优先按 UTF-8 解码，无法解码时依次尝试 GBK 和 Latin-1，保留非 ASCII 文本。

世界资源导出、客户端特效导出与资源搜索的 `--texture-archives` 支持用分号分隔多个目录。相同路径存在不同内容时，导出会报告冲突。地图 DAT 仍由 `--archive` 指定。

使用 `--verify-world-textures` 对照地图清单中的 DTX 与项目 PNG。输入为 JSON 数组，每项包含 `source`、可选的 `resolvedSource`、`sha256`、`archive` 和相对项目的 `texture`。命令核对源文件哈希及解码后的 BGRA 像素，结果写入 JSON。该检查使用导出器的 DTX 解码器，无法独立验证解码算法。

多个目录含同名 REZ 时，校验按资源路径和记录的 SHA-256 选择对应文件。

附加 `--raw-output "D:\.Temp\world-dtx"` 可按源文件 SHA-256 导出 DTX，供独立解码对照。

SPR 清单项可附带 `frames` 和 `frameRate`。命令会核对 SPR 源哈希、帧率、帧顺序及各帧 PNG。SPR 模式的报告包含 `frameSources`，记录 PNG 对应的源 DTX 哈希。

~~~powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --verify-world-textures --texture-archives "<REZ目录>" --manifest "D:\.Temp\textures.json" --project "<Unity项目目录>" --output "D:\.Temp\texture-audit.json"
~~~

用 `--extract-rez-resource --archive "<压缩包.rez>" --resource "<完整路径>" --output "<文件>"` 提取原始资源。客户端特效可单独导出

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-client-fx --texture-archives "<REZ目录>" --query "Around_Water;Zforce_Heli" --output "<数据目录>\client-fx.json" --asset-root "Assets/_Project/Art/Maps/Ship/Effects" --texture-output "<贴图目录>"
```

导出器读取 FXF 中的模型、精灵、曲线和资源路径，并解码精灵帧。支持 LTBModel、Sprite、粒子、模型粒子、动态光源、镜头光晕、相机抖动和非显示节点的基础数据。JSON 保留方向、尺寸和原始属性，供场景生成器换算。模型粒子支持三轴角速度，无法解析的向量仍记录为限制。世界包的 `world.json` 同时记录 DAT 中引用的特效名称。

粒子飞溅仅在比例非零且效果名称非空时记录为待实现。

相机抖动保留起始时间偏移、随机开关和推进间隔。其他类型的非零起始偏移仍记录为限制。

模型粒子按网格保留贴图槽与对应的皮肤资源。导出器读取单一 RenderStyle 的固定功能配置，识别仅使用第一贴图阶段的两种加法混合。其他多阶段配置和无法解析的绑定会记录为限制。

可用 `--resource-aliases <JSON>` 为缺失的 DTX、SPR 或 LTB 指定来源。清单的 `aliases` 数组包含 `requested`、`source`、`sha256` 和 `evidence`。原路径存在时优先使用原资源。替代资源须通过 SHA-256 校验，使用记录写入 `resourceAliases`，相关特效仍标记为未完整还原。

默认遇到缺失或不支持的特效会报错。使用 `--allow-missing` 可导出可用元素，名称保存在 `missingEffects`，缺失路径保存在 `missingResources`。特效的 `complete` 和 `limitations` 记录未支持的选项，`unsupported` 保留源元素和属性。单独检查定义可用

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --inspect-client-fx --texture-archives "<REZ目录>" --query "特效名1;特效名2" --output "<报告.json>"
dotnet run --project .\CFRezManager.csproj -c Release -- --list-client-fx --texture-archives "<REZ目录>" --output "<目录.json>"
```

`--list-client-fx` 输出 FXF 的 SHA-256、特效名称、时长和元素数量，供场景缺项审计使用。

压缩的 FXF 会在读取时解压，来源哈希仍按原始文件计算。批量导出可复用同一份特效目录。

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-client-fx-batch --texture-archives "<REZ目录>" --manifest "<批次.json>"
```

批次 JSON 为数组，每项包含 `query`、`output`、`assetRoot` 和 `textureOutput`。世界贴图可通过 `--world-texture-aliases` 指定带 SHA-256 和证据的候选映射。原路径优先，候选映射会写入清单供审计。

保留完整 DAT 数据可供 Unity 重建模型原点、UV 和光照信息。

```powershell
dotnet run --project .\CFRezManager.csproj -c Release -- --export-world-data --archive "<压缩包.rez>" --resource "TRANSPORTSHIP.DAT" --output "<输出目录>\ShipWorld.dat"
dotnet run --project .\CFRezManager.csproj -c Release -- --export-world-texture --archive "<压缩包.rez>" --resource "map7/transportship/tship_035.dtx" --output "<输出目录>\tship_035.png"
```

贴图按压缩包内完整路径读取。输出文件会被覆盖。

## Star History

<a href="https://www.star-history.com/#LRolinx/CFRezManager&amp;Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=LRolinx/CFRezManager&amp;type=Date&amp;theme=dark">
    <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=LRolinx/CFRezManager&amp;type=Date">
    <img alt="CFRezManager 星标趋势图" src="https://api.star-history.com/svg?repos=LRolinx/CFRezManager&amp;type=Date">
  </picture>
</a>
