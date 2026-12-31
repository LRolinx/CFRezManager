# 批量模型导出

准备任务清单时，可用 [cf-rez](../tools/cf-rez/README.md) 的 `rez_search` 和 `rez_info` 核对逻辑路径和来源包。批量任务的 `physical` 仍取自下方导出的清单，服务中的临时编号只在当前索引内有效。

只需检查单个模型时，可用 `resource_preview` 查看贴图，再用 `model_export` 导出 OBJ 和骨架数据。服务自动关联声明的兼容动作库，来源见 `motions.json`。需要指定跨版本绑定或批量导出皮肤变体时使用下方流程。

批量编辑模型时，在[格式转换](../README.md#格式转换)中先选 **LTB → LTA**，修改后选 **LTA → LTB**。需要压缩文本时选 **LTA → LTC**。下列命令用于带贴图和动作关联的 Unity 导出。

批量模式从资源目录读取模型、贴图和骨骼动画，供 Unity 重建工具使用。先编译项目，再执行以下命令。

```powershell
dotnet build .\CFRezManager.csproj -c Release
dotnet .\bin\Release\net8.0-windows7.0\CFRezManager.dll --model-inventory '<游戏资源目录>' '<清单.tsv>'
dotnet .\bin\Release\net8.0-windows7.0\CFRezManager.dll --texture-inventory '<游戏资源目录>' '<贴图清单.tsv>'
dotnet .\bin\Release\net8.0-windows7.0\CFRezManager.dll --export-model-batch '<游戏资源目录>' '<任务.tsv>' '<输出目录>'
```

任务文件为 UTF-8 TSV，表头依次为 `id`、`model`、`context`、`physical`。`id` 只允许英文字母、数字、连字符和下划线。`model` 是逻辑资源路径，`context` 为贴图选择上下文，`physical` 为可选的压缩包限定路径。同名模型有多个物理副本时须提供限定路径。

每项输出 OBJ、MTL、PNG、变换信息和可用的骨架数据。共享动画以压缩的 CFM1 格式写入 `motions`。`export.done` 表示该项已完成，重新运行时会跳过。`export-status.tsv` 记录结果和缺失贴图数量。子模型只有在骨骼兼容时才绑定，未绑定项保留在骨架数据中。

`--model-inventory` 列出角色、手臂、道具和 UGC 目录中的模型路径及归档校验值。任务文件旁的 `bindings.json` 可提供按资源 ID、网格名和槽位索引组织的贴图路径。批量模式优先使用这些绑定。缺少绑定的条目保留缺项记录。

`--texture-inventory` 列出 `ModelTextures` 中的 DTX 文件。任务目录也可提供 `inferred-bindings.json`，格式与 `bindings.json` 相同。导出报告会将这些绑定标为推定。

角色皮肤变体可单独导出，复用模型预览中的自动匹配规则。预览窗口手动指定的本地贴图只在当前模型上生效，批量导出仍从清单和资源目录读取贴图。

```powershell
dotnet .\bin\Release\net8.0-windows7.0\CFRezManager.dll --character-skin-export '<游戏目录>' '<清单.tsv>' '<输出目录>'
```

清单列为 `id`、`model`、`physical`。输出包含 `plans.jsonl` 和按内容哈希命名的 PNG。每条记录保留网格槽位、皮肤标签和贴图来源。无法解码的模型记录为错误，命令返回非零状态。预览规则中包含推定映射，使用前需核对。

角色动画候选可用 `--character-motion-audit <游戏目录> <清单.tsv> <结果.jsonl> [候选游戏目录]` 检查。清单列为 `id`、`model`、`physical`、`reference`。检查同名角色资源的骨骼层级、绑定矩阵和动画名称。可指定另一套安装查找候选。批量清单旁的 `child-bindings.json` 可指定经过检查的子资源，导出时会再次验证绑定骨骼。

角色几何可用 `--character-geometry-audit <游戏目录> <清单.tsv> <结果.jsonl>` 生成指纹。清单列为 `id`、`model`、`physical`。几何指纹包含网格顺序、顶点、三角形、UV 数据及贴图槽顺序。拓扑指纹忽略顶点位置。错误逐项记录。相同指纹可提供皮肤候选，实际映射仍需核对。

角色皮肤导出遇到同一逻辑路径的不同贴图版本时，会检查模型所在 `rez/RF` 和 `rez` 资源组。组内版本唯一时导出候选，并在 `physicalTexture` 中记录物理路径。此选择仅用于角色皮肤，仍需核对外观。通用贴图解析继续保留冲突状态。

REA 已检查 WeGame 版 `Object_x64.dll` 的 PE 导出表。完整导出表只有 `IsDebugMode`、`ObjectDLLSetup` 和 `SetMasterDatabase`，未发现具名角色动画导出。证据保存在 `docs/evidence/wegame-object-exports.json`，文件 SHA-256 为 `48f846744d1161989e1c5a6d2690c24120002c7609ce3e3fdf1a3580f1251dec`。导出表无法说明内部动画实现。当前角色重建仍依赖资源格式解析和绑定检查。

旧版导出表与 WeGame 版相同。REA 证据摘要保存在 `docs/evidence/legacy-object-exports.json`，对象 SHA-256 为 `a26c4bbdcfd6c71c7aa4ad653aad6e0bb81a59af930b1a26474486e3af7a9643`。摘要保留原始证据 ID。

批量清单旁可提供 `child-declarations.json`。每项包含 `physical`、`md5`、`evidence` 和可选的 `alternative`。导出会检查子模型名称、文件哈希、骨骼层级、标志和动画名称。同资源包关联还会检查 `rez/RF` 路径。跨包候选需显式设为 `alternative`，由项目保留为可选择的版本。

骨骼名称不一致时，可显式设置 `byIndex`。导出会核对每个节点的索引、父索引和标志。也可通过 `retargetTargetPrefix` 和 `retargetSourcePrefix` 映射骨骼名称，核对父子关系和标志后，依据绑定姿态重定向关键帧。此模式要求刚性绑定矩阵，源动画的平移量不缩放。重定向关联需要人工核对外观。

`referenceAlias` 允许使用名称不同的同包子资源，要求骨骼名称、层级、标志和绑定矩阵完全一致。文件哈希仍须匹配。映射方式会参与动画缓存键计算。

骨骼名称相同但绑定姿态不同时，可设置 `retargetIdentity`。导出会核对骨骼名称、父子关系、标志和刚性绑定矩阵，并将关键帧转换到目标绑定姿态。该选项与前缀映射及 `byIndex` 互斥。

角色皮肤导出可在清单旁读取 `<清单>.textures.json`，以模型 ID 和槽位指定推定贴图。仅当原生皮肤计划为空时接受这些关联。贴图路径须位于角色或手臂贴图目录，槽位须存在于模型中。

`<清单>.physical-textures.json` 可按模型 ID 和逻辑贴图路径指定 `physical`、`md5`。导出会核对路径及归档校验值，并将物理路径写入结果。此选项仅接受角色和第一人称手臂贴图。
