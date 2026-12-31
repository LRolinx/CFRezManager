# cf-rez

Windows 本地 MCP 服务，通过标准输入输出查询 REZ 包和散文件。服务复用 CF Rez Manager 的归档读取器与模型解码器，可以独立运行。

[给 AI 的安装与调用步骤](AI.md) · [源码](https://github.com/LRolinx/CFRezManager/tree/main/tools/cf-rez)

## 何时使用

- 在多个包中查找同名资源、核对来源或提取一份原始文件。
- 检查模型的网格、骨骼和动画，按网格查找贴图候选。

## 何时不要用

交互预览、格式转换和重新打包请使用桌面程序。整批导出角色到 Unity 见[批量模型导出](https://github.com/LRolinx/CFRezManager/blob/main/docs/character-batch.md)。

## 安装与依赖

Windows x64，使用 .NET 8 SDK 或更高版本编译，运行需要 .NET 8 Desktop Runtime。首次构建从 NuGet 还原依赖。使用已安装副本时无需源码或 SDK。

从仓库根目录打开 PowerShell，替换资源目录后运行。请选择仅含允许访问的资源的目录。

```powershell
.\tools\cf-rez\install.ps1 -ResourceRoot 'D:\Games\CF\rez'
```

默认安装到 `tools\cf-rez\bin\installed`。可加 `-InstallDir 'D:\Tools\cf-rez'` 自定位置。默认关闭提取，若需要可另加 `-ExportDir 'D:\Exports\CF'`。升级时先停止该服务，使用相同参数重跑脚本。安装会更新目标目录的服务、说明、测试及两份配置片段，保留客户端现有配置。

## 启动方式

客户端从安装目录直接启动 `server\CFRez.Mcp.exe`，使用 UTF-8 stdio。服务在首次查询时才扫描目录，直接双击会等待协议输入。无需启动桌面程序或监听端口。

在安装目录执行 `python .\smoke_test.py` 可检查握手、六个工具、目录缓存和导出限制。测试需要 Python 3.9+，使用独立的临时样本，成功时输出 `PASS`。日常使用不需要 Python。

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
| `CFREZ_EXPORT` | 可选。留空禁止导出，设置后只允许向此目录新建文件 |
| `CFREZ_CACHE` | 可选。默认 `%LOCALAPPDATA%\CFRezManager\cf-rez\v1`，保存每个包的目录索引 |

## 工具清单

先调用 `rez_search` 或 `rez_list`，从响应取 `snapshot` 和文件的 `id`。同名副本有各自的编号。下表的 `S` 和 `7` 仅为示例。结果同时提供 `structuredContent` 和等价的 JSON 文本。

| 工具 | 参数与示例 | 返回与常见问题 |
| --- | --- | --- |
| `rez_search` | `{"query":"AK47 .ltb","limit":10}` | 包名和逻辑路径忽略大小写，空格分词且全部匹配。查询长度 1–512 字符 |
| `rez_list` | `{}` 列根目录，`{"folder":"Models","archive":"rf001.rez"}` 指定包 | 列一层文件和子目录。省略包名时合并各来源目录，文件保留副本。路径不存在时返回空页 |
| `rez_info` | `{"snapshot":"S","id":7}` | 路径、来源包、扩展名、字节数及归档记录的 MD5。散文件来源包和校验值为空。编号过期需重查 |
| `rez_extract` | `{"snapshot":"S","id":7,"confirm":true}` | 返回新文件路径和字节数。未启用导出、未确认、目标已存在或超过 512 MiB 时失败 |
| `model_inspect` | `{"snapshot":"S","id":7,"limit":5}` | 网格、顶点和三角面统计，支持的 LTB 还可列骨骼、动画和子模型。非模型或格式不支持时返回错误 |
| `texture_resolve` | `{"snapshot":"S","id":7,"offset":0}` | 各网格主槽的匹配依据及候选编号。`unresolved` 表示当前规则未找到候选 |

分页工具支持 `offset`（默认 0）和 `limit`（默认 20，范围 1–100）。用 `nextOffset` 取下一页，空值表示结束。`model_inspect` 的各列表共用分页参数。查询和浏览还可传 `refresh:true` 重新枚举目录，旧编号全部失效。`skippedArchives` 是无法读取或条目越界而跳过的包数，不含无目录签名的分片。

模型输入上限 128 MiB。原生 D3D v25 LTB 可读取骨骼数据，LTA 和 LTC 主要提供预览几何。贴图按直接引用、路径变体、预览规则、编号和同名路径寻找，保留最佳匹配层次的副本。每个网格最多列 8 条，`candidateCount` 表示总数。`exact` 为唯一的直接路径匹配，`candidate` 为推定，`ambiguous` 表示多个候选。未读取外部配置表或比对像素，结果可能与桌面预览不同。

## 安全与权限

使用互不包含的本地资源、缓存、安装和输出目录，避免盘符根目录、链接及目录联接。仅处理可信来源的资源包。服务不提供任意路径读取、命令执行、联网或回写原包的工具。它会写本地缓存。导出时使用 `快照-编号-原文件名`，不接受自定义目标文件名，不覆盖同名文件。客户端可以访问资源目录内的散文件，请避免选择整个磁盘、用户目录或混有私密文件的目录。

## 维护

- `0.1.0` 首版提供六个工具、分页、目录缓存和可选提取。`Program.cs` 注册工具，`Settings.cs` 校验目录，`ResourceIndex.cs` 建立索引，`ModelTools.cs` 处理模型与贴图。
- 替换文件后刷新。缓存依据包路径、大小和修改时间判断有效性。若替换时保留了大小和时间戳，可指定新的空缓存目录并重启。
- 若启动失败，检查 `dotnet --list-runtimes` 中的 `Microsoft.WindowsDesktop.App 8.0.x`，再核对客户端的可执行文件和资源目录路径。查看实际资源可用性时，除冒烟测试外还要对已配置目录运行一次查询。
