# pcl-mods.json：Prism 整合包的 mod 清单

Prism / MultiMC 整合包可以在**包根目录**（与 `mmc-pack.json`、`instance.cfg` 同级，不是 `minecraft/` 下）放一份 `pcl-mods.json`，声明哪些 mod 不打进包里、安装时按清单从网络下载。PCL Harness 3.12.4 起支持。

没有这份清单时，安装行为与以前完全一致，其他整合包格式（CurseForge / Modrinth / HMCL / MCBBS）不受影响。

## 格式

```json
{
  "format": 1,
  "mods": [
    {
      "path": "mods/example-1.0.jar",
      "sha1": "2724bae4384072b745dabdff6a920e44a189d2ab",
      "size": 4096,
      "urls": ["https://cdn.modrinth.com/data/xxxx/versions/yyyy/example-1.0.jar"]
    }
  ]
}
```

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `format` | 是 | 必须是整数 `1`，其他值直接中止安装 |
| `mods` | 否 | 条目数组；整个文件只有 `format` 时等同于没有清单 |
| `mods[].path` | 是 | 相对实例目录的路径，必须以 `mods/` 开头（允许 `mods/1.12.2/…` 这类子目录）；反斜杠会被当成 `/` |
| `mods[].sha1` | 是 | 40 位**小写**十六进制，下载后逐文件校验 |
| `mods[].size` | 否 | 字节数；写了就额外校验长度 |
| `mods[].urls` | 是 | 至少 1 个 `https` 地址；每个地址会自动追加一份 Modrinth / ForgeCDN 镜像备用 |
| `mods[].curseforge` | 否 | 第一版不支持，会记一条警告后忽略 |
| `mods[].source` | 否 | 只记录，不参与下载 |

## 允许的下载域名

`cdn.modrinth.com`、`cdn-raw.modrinth.com`、`edge.forgecdn.net`、`mediafilez.forgecdn.net`、`media.forgecdn.net`。只接受 `https`，`http`、回环地址（`localhost`、`127.0.0.1`）与内网地址一律拒绝。

## 安装行为

1. 清单在解压**之前**解析：任何不合法（格式、路径越界、绝对路径、盘符、坏 sha1、非 https、白名单外域名、缺地址）都会立即中止，不会创建或留下半个实例目录。
2. 清单里的文件在包内文件解压**之后**下载，与包内同名文件以清单为准；发现同名冲突会记一条警告（区分「包内同名」与「实例里已有的旧文件」）。
3. 目标文件已存在且 sha1 相符时跳过；sha1 不符时覆盖并记一条警告。
4. 每个文件先下载到 `<目标>.pcl-tmp`，校验通过后才替换目标文件；失败只删除临时文件，不会破坏已有文件。
5. 单个文件下载失败最多列出前 5 个失败文件名后中止安装。
6. 成功时日志里有一行：`整合包 mod 清单：N 个条目，需下载 M 个，跳过 K 个（sha1 相符）`。

## 边界

`mmc-pack.json`、`instance.cfg`、`patches/`、`minecraft/compat/`、`minecraft/PCL/` 等文件不受这份清单影响，仍按 Prism 整合包的原有规则处理；清单只负责 `mods/` 下声明的文件。
