# cf-rez

Windows 本地 MCP 服务，通过标准输入输出查询 REZ 包和散文件。服务复用 CF Rez Manager 的归档读取器与模型解码器，可以独立运行。

[给 AI 的安装与调用步骤](AI.md) · [源码](https://github.com/LRolinx/CFRezManager/tree/main/tools/cf-rez)

## 何时使用

- 在多个包中查找同名资源、核对来源或提取一份原始文件。
- 检查模型的网格、骨骼和动画，按网格查找贴图候选。
- 预览模型和图片，查 CFT、追踪直接引用、对比资源版本或导出单个模型。

## 何时不要用

交互预览、批量格式转换和重新打包请使用桌面程序。整批导出角色到 Unity 见[批量模型导出](https://github.com/LRolinx/CFRezManager/blob/main/docs/character-batch.md)。

## 安装与依赖

Windows x64，使用 .NET 8 SDK 或更高版本编译，运行需要 .NET 8 Desktop Runtime。首次构建从 NuGet 还原依赖。使用已安装副本时无需源码或 SDK。

从仓库根目录打开 PowerShell，替换资源目录后运行。请选择仅含允许访问的资源的目录。

```powershell
.\tools\cf-rez\install.ps1 -ResourceRoot 'D:\Games\CF\rez'
```

默认安装到 `tools\cf-rez\bin\installed`。可加 `-InstallDir 'D:\Tools\cf-rez'` 自定位置。需要比较两个版本时加 `-BaselineRoot 'D:\Games\CF-old\rez'`。需要提取、导出或转换时加 `-ExportDir 'D:\Exports\CF'`。这两项默认关闭。

升级时先停止该服务，使用相同参数重跑脚本。安装会更新目标目录的服务、说明、测试及两份配置片段，保留客户端现有配置。若参数有变动，请同步更新客户端中的环境变量。

## 启动方式

客户端从安装目录直接启动 `server\CFRez.Mcp.exe`，使用 UTF-8 stdio。服务在首次查询时才扫描目录，直接双击会等待协议输入。无需启动桌面程序或监听端口。

在安装目录执行 `python .\smoke_test.py` 可检查握手、12 个工具、目录缓存和导出限制。测试需要 Python 3.9+，使用独立的临时样本，成功时输出 `PASS`。日常使用不需要 Python。另用 `python .\smoke_test.py --check-config` 验证本地配置和当前资源目录。

## 客户端配置

安装目录的 `mcp.json` 和 `mcp.toml` 已填入绝对路径。根据客户端格式，合并 JSON 的 `mcpServers.cf-rez` 条目或 TOML 的 `[mcp_servers.cf-rez]` 及其环境变量表，重新加载客户端。不要直接覆盖整个配置文件。使用本地工具箱时也可参考工具箱的 `docs/06-adoption.md`。

```json
{
  "mcpServers": {
    "cf-rez": {
      "command": "D:/Tools/cf-rez/server/CFRez.Mcp.exe",
      "args": [],
      "env": { "CFREZ_ROOT": "D:/Games/CF/rez", "CFREZ_EXPORT": "" }
    }
  }
}
```

| 环境变量 | 用途 |
| --- | --- |
| `CFREZ_ROOT` | 必填。递归读取该目录中的 REZ 和散文件 |
| `CFREZ_BASELINE` | 可选。用于目录对比的旧版资源根目录，只读。留空仍可对比当前索引的两个文件 |
| `CFREZ_EXPORT` | 可选。留空禁止导出，设置后只允许向此目录新建文件 |
| `CFREZ_CACHE` | 可选。默认 `%LOCALAPPDATA%\CFRezManager\cf-rez\v1`，保存每个包的目录索引 |

## 工具清单

先调用 `rez_search` 或 `rez_list`，从响应取 `snapshot` 和文件的 `id`。同名副本有各自的编号。下表的 `S` 和 `7` 仅为示例。结果同时提供 `structuredContent` 和等价的 JSON 文本。

| 工具 | 参数与示例 | 返回与常见问题 |
| --- | --- | --- |
| `rez_search` | `{"query":"MI 无皮肤 .ltb","limit":10}` | 空格分词，忽略大小写。支持近战命名和中文别名。`literal:true` 只按包名和逻辑路径做子串查询。长度 1–512 字符 |
| `rez_list` | `{}` 列根目录，`{"folder":"Models","archive":"rf001.rez"}` 指定包 | 列一层文件和子目录。省略包名时合并各来源目录，文件保留副本。路径不存在时返回空页 |
| `rez_info` | `{"snapshot":"S","id":7}` | 路径、来源包、扩展名、字节数及归档记录的 MD5。散文件来源包和校验值为空。编号过期需重查 |
| `rez_extract` | `{"snapshot":"S","id":7,"confirm":true}` | 返回新文件路径和字节数。未启用导出、未确认、目标已存在或超过 512 MiB 时失败 |
| `model_inspect` | `{"snapshot":"S","id":7,"limit":5}` | 网格、顶点和三角面统计，支持的 LTB 还可列骨骼、动画和子模型。非模型或格式不支持时返回错误 |
| `texture_resolve` | `{"snapshot":"S","id":7,"offset":0}` | 各网格主槽的匹配依据及候选编号。`unresolved` 表示当前规则未找到候选 |
| `resource_preview` | `{"snapshot":"S","id":7,"size":512,"yaw":-25,"pitch":25,"textures":true}` | 返回 PNG 图片块和尺寸。模型无三角面或视角下没有可见面时无法预览 |
| `table_query` | `{"snapshot":"S","id":8,"column":"RecordId","query":"42"}` | 返回 CFT 列名、类型及匹配行。列名需完整匹配。省略筛选条件可先查看表结构 |
| `resource_dependencies` | `{"snapshot":"S","id":7,"limit":10}` | 列出模型、配置或表格的直接引用和候选编号。不展开多级引用 |
| `resource_compare` | `{"snapshot":"S","id":7,"otherId":9}` 或 `{"snapshot":"S","query":".ltb","status":"added"}` | 对比两个文件的内容，或相对旧目录列出变化。只给一个编号会报错 |
| `model_export` | `{"snapshot":"S","id":7,"textures":true,"externalMotions":true,"confirm":true}` | 新建目录并返回 OBJ、MTL、贴图、骨架和动作关联记录。纯动作库没有可导出的网格 |
| `format_convert` | `{"snapshot":"S","id":7,"target":"lta","confirm":true}` | 转换单个文件并返回输出路径和大小。必须明确指定目标格式 |

分页工具支持 `offset`（默认 0）和 `limit`（默认 20，范围 1–100）。用 `nextOffset` 取下一页，空值表示结束。`model_inspect` 的各列表共用分页参数。查询和浏览还可传 `refresh:true` 重新枚举目录，旧编号全部失效。`skippedArchives` 是无法读取或条目越界而跳过的包数，不含无目录签名的分片。

模型输入上限 128 MiB。原生 D3D v25 LTB 可读取骨骼数据，LTA 和 LTC 主要提供预览几何。贴图按直接引用、路径变体、预览规则、编号和同名路径寻找，保留最佳匹配层次的副本。每个网格最多列 8 条，`candidateCount` 表示总数。`exact` 为唯一的直接路径匹配，`candidate` 为推定，`ambiguous` 表示多个候选。未读取外部配置表或比对像素，结果可能与桌面预览不同。

### 查找早期近战道具

`MI` 常见于早期刀具和其他近战道具的基础外观，也有活动和皮肤变体。`rez_search` 将独立关键词 `MI` 识别为文件名前缀，匹配 `MI_`、`PV-MI_`、`QV-MI_` 等写法，兼容大小写、连字符和下划线。`MIN_BODY`、`MissileBox` 不属于此类。使用 `literal:true` 可恢复普通子串检索。

| 查询 | 范围 |
| --- | --- |
| `MI .ltb` | MI 模型和动作库，优先返回基础外观的实体模型 |
| `早期无皮肤刀 .ltb` | 仅返回按命名推定的 MI 基础款 |
| `近战 .ltb` | 同时查找常见的非 MI 命名，如 `PV-KNIFE`、`QV-AXE` |
| `MI 尼泊尔 GR` | 兼容 `KUCRI` 和 `KUKRI` 两种拼写，筛选 GR |
| `MI 武士刀 .dtx` | 查找武士刀贴图。也支持警棍、马来剑、砍刀、扳手等名称 |

`nameHint.role` 标出 `pvModel`（第一人称模型）、`qvModel`（武器展示模型）、`pvMotionCandidate`（可能的共用动作库）、`texture` 或 `model`。`baseCandidate` 依据文件名推定。`WOMAN`、`MAN`、`GR`、`BL` 视为角色或阵营后缀，`wcg2011`、`RedDragon` 等额外标识会排除在基础款之外。该判断不证明发行时间和皮肤状态。基础款同样需要贴图。

### 预览与导出

`resource_preview` 支持 LTB、LTA、LTC 模型及 DTX、DDS、TGA、图片 BIN、PNG、JPEG、BMP、GIF 首帧。`content[1]` 为 MCP 图片块。`size` 为最长边，范围 64–1024 像素，默认 512。小图不放大。模型采用正交投影，`yaw` 和 `pitch` 单位为度。超过 100 万顶点或三角面的模型无法预览。绘制开销过大时可调小尺寸。普通图片上限为 4096 × 4096 个像素。

模型预览和导出默认按主槽选择唯一候选。预览使用第一套 UV 和简化光照。缺失、歧义、不可解码的贴图不会强行绑定。`textures:false` 关闭贴图。单张贴图输入上限 64 MiB，累计 256 MiB，累计像素上限 64 × 1024²。`textureBindings` 最多返回前 20 项，导出目录的 `bindings.json` 保留完整记录。

第一人称 MI 基础款的武器槽 2 可匹配去掉角色和阵营后缀的同名 DTX，推定依据为 `miBaseTexture`。手和前臂不会套用该规则。

`model_export` 沿用 Blender 导出的居中和缩放。OBJ 与 MTL 保存静态几何和材质，骨架、蒙皮、内嵌和关联动作保存在 `model.rig.jsonl`。用 `externalMotions:false` 可关闭自动关联。

### 外部动作库

导出时按原生 LTB 声明的路径后缀在当前索引中查找，支持仅声明文件名及跨包引用。优先同一逻辑目录，在同一目录优先级内优先同包。候选需要有可用动画、骨架层级和名称匹配，模型如有动作绑定还会核对名称和顺序。`FvARM-bone` 手臂骨架有数字尾缀差异时，仅在节点索引、父子关系、标志及去掉尾号的骨名逐项一致时允许按索引关联，记录为 `numberedArm`。请在目标场景复核这类动作。

同优先级的兼容副本内容不同会标为 `ambiguous`。缺少声明、没有兼容库或匹配有歧义时保留内嵌动作，不按武器名称猜测。只关联直接声明的独立动作库，不递归加载子库或导入动作库的参考网格。每次最多读取 64 个候选，单个 128 MiB，合计 256 MiB。

`animationCount` 为总动作数，`embeddedAnimationCount` 和 `externalAnimationCount` 分别列出来源。`motionLibraries` 返回前 20 条关联记录，`motionsPath` 指向完整 `motions.json`。状态包括 `linked`、`missing`、`incompatible`、`unreadable`、`ambiguous`、`limit` 和 `disabled`。`resource_dependencies` 可在导出前查看同名候选，`declaredSuffix` 仅表示路径后缀匹配。

### 查表与直接依赖

`table_query` 的 `query` 按子串匹配，忽略大小写。省略 `column` 时检查所有字段和记录号。`rows[].values` 与 `columns` 同序，`recordId` 单独返回。长文本显示前 512 字符，`clipped` 表示发生截断。单页文本约 65,536 字符，按 `nextOffset` 继续读取。

`resource_dependencies` 检查模型主贴图、LTB 声明的子模型及 LTA、LTC、CFT 文本中的已知扩展名路径。文本引用按路径去重并保留首个来源。最多收集 16,384 个不同的文本引用，达到限制时检查 `truncated`。每项最多返回 8 个候选，不推断脚本运行时拼出的路径。

### 对比版本

提供 `id` 和 `otherId` 时，分别读取当前索引中的两个文件，返回 SHA-256 和内容是否相同。单文件上限 512 MiB。省略两个编号时，按不区分大小写的逻辑路径比较 `CFREZ_BASELINE` 与 `CFREZ_ROOT`。`query` 是路径子串。`counts` 汇总路径筛选后的所有状态，`total` 是状态筛选后的数量。每条路径最多展示两端各 8 个副本，只有 `after` 中的编号可供当前索引调用。

`status` 默认 `differences`，可选 `all`、`added`、`removed`、`changed`、`moved`、`unchanged`、`unknown`。副本数量或内容不同归为 `changed`，仅来源包变化归为 `moved`。目录模式优先使用归档记录的 MD5，缺少校验值时读取内容计算 SHA-256，无法读取或超过读取上限时返回 `unknown`。核对跳过的包数，替换任一版本后都要刷新索引。

### 格式转换

支持 LTC ↔ CSV、LTC ↔ LTA、LTA ↔ LTB、CFT → XLSX，以及 DTX、DDS、TGA、图片 BIN → PNG。`target` 填输出扩展名。生成 LTC 时可选 `storage` 为 `auto`、`crossfire` 或 `standard`。生成 LTB 仅支持模型文本。单次输入上限 128 MiB。输出重名时自动编号。

## 安全与权限

使用互不包含的本地资源、基准、缓存、安装和输出目录，避免盘符根目录、链接及目录联接。仅处理可信来源的资源包。服务不提供任意路径读取、命令执行、联网或回写原包的工具。它会写本地缓存。提取、模型导出和转换均要求 `CFREZ_EXPORT` 和 `confirm:true`，不接受自定义目标路径，不覆盖同名文件。客户端可以访问资源目录内的散文件，请避免选择整个磁盘、用户目录或混有私密文件的目录。

## 维护

- `0.3.0` 模型导出自动关联外部动作库，新增 MI 近战道具检索、基础外观提示和第一人称武器贴图匹配。
- `0.2.0` 增加模型与图片预览、CFT 查询、直接依赖、双版本对比、模型导出及单文件转换。新增工具入口位于 `ResourceOperations.cs`。
- `0.1.0` 首版提供六个工具、分页、目录缓存和可选提取。`Program.cs` 注册工具，`Settings.cs` 校验目录，`ResourceIndex.cs` 建立索引，`ModelTools.cs` 处理模型与贴图。
- 替换文件后刷新。缓存依据包路径、大小和修改时间判断有效性。若替换时保留了大小和时间戳，可指定新的空缓存目录并重启。
- 若启动失败，检查 `dotnet --list-runtimes` 中的 `Microsoft.WindowsDesktop.App 8.0.x`，再核对客户端的可执行文件和资源目录路径。查看实际资源可用性时，除冒烟测试外还要对已配置目录运行一次查询。
