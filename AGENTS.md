# RimLumen 代理规则

## 验证

日常验证（均须退出码 0）：

- `pwsh -NoProfile -File Tools/build.ps1`：构建解决方案。
- `pwsh -NoProfile -File Tools/test-offline.ps1`：运行全部离线单元测试（`-Filter <名称片段>` 按需过滤）。

改动打包内容或构建配置时，加跑 `pwsh -NoProfile -File Tools/pack-release.ps1`。

## 实机

- 代理不得启动或关闭 RimWorld（包括 `Tools/launch-showcase.ps1`）；实机画面由用户查看。不写游戏内探针宿主、Vulkan 日志正则门禁或跨进程自动化，不将实机结果作合并/发布前置条件。
- `Tools/launch-showcase.ps1 -Benchmark <jsonPath>` 仅在用户明确要求压测时手动运行，不进门禁。

## 离线测试

- `Tests/` 只测不依赖游戏宿主的纯逻辑契约（如 `std140` 布局、DAG 校验、曲线、解析器与状态机）；不写 DTO getter 对抄测试，不断言默认值/常量，不测框架。

## 生产代码

- 零测试污染：不加专供测试或探针读取的字段、计数器、日志钩子、旁路注册表、开关或注入点。
- 宿主依赖收在明确边界上，测试直调边界内侧纯逻辑（如 `ShaderPackCatalog.ScanRoots`）。
- 外部输入（`pack.json`、`.lumen.json`、XML Def、Mod 设置）在解析器和 `ShaderPackGraphValidator` 处一次校验并归一化为强类型。
- 内部信任上游不可变契约；渲染热路径不重复判空、`Clamp`、越界检查或静默回退。
