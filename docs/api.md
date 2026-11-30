# RimLumen 模组开发 API 手册

本文面向需要在《环世界》1.7（Waylith / Vulkan 引擎）中使用 RimLumen 制作特效的模组作者。所有接口、字段与限制均对应当前 `RimLumen.Core` 源码。

---

## 一、快速接入方式

按接入需求，可以选以下三种方式之一：

1. **纯数据特效定义（不需要引用 DLL）**：在你的模组 `About/About.xml` 中把 `NekoYukari.RimLumen` 加入 `modDependencies` / `loadAfter`，然后编写 XML `LumenEffectDef` 或 `.lumen.json` 特效文件。
2. **C# 调用播放（只读名称或动态造特效）**：在你的 `.NET 10`（`net10.0`）C# 项目中引用 `RimLumen.Core.dll`（位于本模组 `1.7/Assemblies/RimLumen.Core.dll`）及游戏程序集，使用游戏 `Moddev` 自带的 .NET 10 SDK 编译，并通过 `RimLumen.Core.Api.RimLumenApi` 播放或注册特效（详见第六章「项目配置与编译指引」）。
3. **可编程光影包（ShaderPacks，不需要引用 DLL）**：在模组 `1.7/ShaderPacks/<PackFolder>/` 下编写 `pack.json` 与 GLSL `#version 450` 片段着色器，声明自定义后处理 Pass、渲染目标、历史缓冲与玩家实时滑杆。

---

## 二、坐标系、空间平面与时间同步

### 1. 世界坐标系约定

《环世界》1.7 为 2.5D 正交/透视俯视视角，世界坐标轴定义如下：

- `+X`：东（屏幕向右）
- `+Y`：从地面向上
- `+Z`：北（屏幕向上）

地面是固定的世界平面 `Y = 0`。播放原点 `LumenPlayRequest.OriginWorld.Y` 和所有世界位置的 Y 都是离地高度，单位为格，不是《环世界》的绘制层高度。节点的 `LocalPosition` 仍是相对父节点的偏移；根节点相对播放原点。

### 2. 节点空间平面（`LumenSpacePlane`）

| 枚举值 | 数值 | 旋转行为 | 常见用途 |
| --- | --- | --- | --- |
| `GroundXZ` | `0` | 原样使用节点自身的 `LocalRotation`，不加额外俯仰旋转 | 贴地法阵、地面光环、水平扩散波、任意 3D 朝向子发射器（如 RimUnity 导入资产） |
| `Vertical3D` | `3` | 节点矩阵与 `GroundXZ` 相同，模拟保持真 3D。只有显示随相机变化：离地 `h` 格，在原版正俯视 2D 相机下向屏幕上方偏移 `0.5 × h` 格；在 3D 相机下按完整世界高度显示，IsoRim 的 Y 轴压缩会被抵消。 | 烟花、喷泉、上升弹体的拖尾 |

例如，播放原点在离地 `2` 格处时，原点本身在 2D 中比地面高 `1` 格。若 XZ 不变，原点再升 `4` 格，拖尾就向屏幕上方延伸 `2` 格。`GroundXZ` 不使用这套投影。空间平面取值 `1`、`2` 均无效。

原版 2D 使用俯角 60° 的正交投影：沿屏幕上方的地面分量乘以 `sin 60° ≈ 0.866`，高度分量乘以 `cos 60° = 0.5`，沿屏幕右方的分量不变。球投影为正圆，水平圆环投影为纵向压缩的椭圆。投影方向随相机旋转。`StretchedVelocity` 的速度和 `Local` 的轴使用同一线性映射；绘制层为 `MoteOverhead`。

在原版正俯视 2D 相机下，所有节点都绘制在 `MoteOverhead` 层。`GroundXZ` 粒子、Ribbon 和扭曲保留世界 XZ，以 `MoteOverhead` 高度绘制，因此地形不会遮住它们。每个 `Vertical3D` 节点以自身地面 XZ（`Y = 0`）为锚点；节点周围的形状经过 60° 正交俯视投影，节点自身落在所在格。

本地空间粒子使用节点当前的地面 XZ；世界空间粒子使用出生时节点的地面 XZ。由子发射器事件产生的世界空间粒子以事件点的 XZ 为锚点。每个 Ribbon 采样点以自身 XZ 为锚点，因此光束两端都落在各自的格上。L2 以 `1/32` 格精度记录出生锚点，范围为 `±1024` 格。在 IsoRim 等倾斜相机下，`GroundXZ` 保留真实世界几何，`Vertical3D` 抵消世界高度的压缩。

### 地面接触过期（`EmitterSpec.KillBelowFloor` / `killBelowFloor`）

`killBelowFloor`（默认 `false`）在 C# `EmitterSpec.KillBelowFloor`、`.lumen.json` 发射器对象以及 XML `LumenEffectDef` 的 `<emitter>` 中均可设置。为 `true` 时，粒子在世界位置 `Y < 0` **且**世界速度 `vY < 0`（正在下落）的那一帧过期并被回收；在地面以下但仍上升、或恰在地面上刚发射的粒子不受影响。L1（CPU）与 L2（GPU compute）行为一致，与空间平面无关，局部空间模拟的发射器按其世界矩阵换算后判定。

> 提示：所有发射形状中，`Cone`（圆锥）的默认主喷射轴是局部 `+Y`。想让粒子沿真实高度向上喷出并落回，请给节点设 `Vertical3D`，把世界空间重力设为 `(0, -1, 0)`，需要落地即消失时再设 `KillBelowFloor`。

### 3. 游戏时间同步

默认情况下，粒子模拟与节点时间轴使用本帧实际完成的 tick 数 / 60 作为步长；没有完成 tick 或宿主因 `LongEventHandler.ShouldWaitForEvent` 跳过游戏更新时为 `0`，暂停仍照常绘制；真实时间照常推进。不再用墙钟步长乘速度档位。原版 `TickRateMultiplier`：Normal=1、Fast=3、Superfast=6（无事发生时 12、无地图时 18）；Ultrafast=15（无地图 150、UltraSpeedBoost 20000），强制普通速度时为 1。实际 tick 循环还受每帧耗时预算限制。来源：`Verse.TickManager`，`Assembly-CSharp.decompiled.cs:52605–52646,52853–52888`。需要实时时钟的特效，传入 `realTime: true`。

---

## 三、资产格式 1：`.lumen.json` 数据文件（推荐纯资产定义）

### 1. 文件位置与 ID 解析

RimLumen 在启动阶段自动扫描所有启用模组的以下两个目录（递归匹配 `*.json`）：

- `<ModRoot>/1.7/Data/RimLumen/`
- `<ModRoot>/Data/RimLumen/`

假设你的模组 `packageId` 为 `Author.MyMod`，文件位于 `1.7/Data/RimLumen/Spells/Fireball.lumen.json`，注册后会生成两组可用 ID：

1. **全限定 ID**：`Author.MyMod:Spells/Fireball`（始终指向你自己的资产，不会撞名）。如果 JSON 内声明了不同的 `effectId`，也会同时注册 `Author.MyMod:<effectId>`。
2. **裸短名**：`Spells/Fireball`（以及 JSON 内的 `effectId`）。裸短名采用**先到先得**规则，后加载的模组不会静默覆盖先加载模组的同名短名。

开发调试菜单中的「Reload effect assets」会按当前启用模组的顺序重建一次资产快照：先扫描 `1.7/Data/RimLumen/`，再扫描 `Data/RimLumen/`，最后加入已加载的 XML `LumenEffectDef`。本次扫描得到的 ID 会以新解析的不可变实例替换同名资产，包括代码注册的资产。文件被删除或解析失败时，仅释放仍由扫描拥有的旧 ID；裸短名按先到先得交给下一个仍存在的候选，日志会记录旧的来源与新的来源。无关的代码注册保持不变，旧扫描键后来被代码覆盖的也不会被删除；已播放实例继续使用其旧资产。该操作不会重读 XML 文件，修改 XML 后仍需重启游戏。

开发者模式下进入地图后，可在调试动作「RimLumen → Effect preview window...」打开特效预览窗口：列出已注册特效及来源（JSON、XML、代码注册），支持多关键词搜索；可在镜头中心或点选的地图格播放（`Y = 0`，资产用到 `DepthMask` 或 `EndAtTarget` 时自动补地面参考 Z 与默认目标点），按状态按钮切换或从指定状态重新起播，以及重新播放、全部停止。窗口里的「重载特效资产」即上述重载，本次重载写入日志的错误和警告直接显示在窗口顶部。关闭窗口会停止并释放它起播的所有实例。窗口非模态，地图上的 `interactionEvents` 鼠标交互照常生效。

使用 `RimUnityAssetProvider` 的调用方可再次调用 `RegisterPackageRoot`，即使路径未变也会清空延迟加载的目录和已翻译资产缓存。之后解析时会重新读取目录和资产；已取得的旧资产实例保持不变。

### 2. JSON 解析规则

- 键名采用 camelCase，解析时**大小写不敏感**，允许 `//` 注释和尾逗号。
- **未知键名会直接报错**，用于尽早暴露拼写错误。
- 向量支持 `[x, y, z]`、`{ "x": ..., "y": ..., "z": ... }` 或单个数字（等比 `x = y = z`）。
- 粒子颜色按原版场景存储编码编写：RGB 必须有限且非负，上限不限；alpha 必须有限且在 `[0,1]` 内。RGB 的 `1` 为原版满亮度，`>1` 可用于 HDR。`hdrIntensity` 和运行时 `intensity` 必须有限且非负，只缩放 RGB；无效的运行时 `intensity` 在修改前抛出 `ArgumentOutOfRangeException`。点光颜色 RGB 仍须在 `[0,1]` 内。JSON 颜色支持 `[r, g, b, a]`、`[r, g, b]`（alpha 为 1）或 `{ "r": ..., "g": ..., "b": ..., "a": ... }`。
- 已移除或改名的旧键会被拒绝，错误信息指出新键或移除状态：`startColorLinear` 改名为 `startColor`；渐变停靠点 `rgbaLinear`、点光 `colorLinear` / `colorRgb` 改名为 `color`；`bloomWeight` 与 `hdrMultiplier` 已移除。不提供兼容别名。
- 枚举支持名称字符串或整数。
- `startLifetime`、`startSpeed`、`startSize` 写单个数字时等价于 `Min = Max`，也可以分开写 `...Min` / `...Max`。

### 3. 完整结构与字段默认值

```json
{
  "effectId": "MyFireball",
  "defaultDuration": 2.0,
  "nodes": [
    {
      "name": "core",
      "parentIndex": -1,
      "spacePlane": "GroundXZ",
      "depthMask": "None",
      "localPosition": [0, 0.5, 0],
      "localYawDegrees": 0,
      "localScale": 1,
      "emitter": {
        "name": "core",
        "preferredTier": "L2_GpuCompute",
        "maxParticles": 1024,
        "duration": 1.0,
        "looping": false,
        "worldSpaceSimulation": true,
        "rateOverTime": 0,
        "bursts": [[0.0, 200], { "time": 0.5, "count": 100, "probability": 0.5 }],
        "shape": "Point",
        "shapeExtents": [1, 1, 1],
        "coneAngleDegrees": 25,
        "startLifetimeMin": 1.0,
        "startLifetimeMax": 1.0,
        "startSpeedMin": 0,
        "startSpeedMax": 0,
        "startSizeMin": 1.0,
        "startSizeMax": 1.0,
        "startColor": [1, 1, 1, 1],
        "materialTint": [1, 1, 1, 1],
        "colorSpace": "Stored",
        "sizeOverLifetime": [[0, 1], [1, 0]],
        "colorOverLifetime": [[0, [1, 1, 1, 1]], [1, [1, 0.3, 0.1, 0]]],
        "forceFields": [
          {
            "kind": "GravityDrag",
            "centerOrAxis": [0, 0, -1],
            "parameters": [0.5, 0, 0],
            "radius": 5,
            "strength": 9.8,
            "frequency": 1
          }
        ],
        "textureKey": null,
        "flipbookTilesX": 1,
        "flipbookTilesY": 1,
        "flipbookCycles": 1,
        "blendMode": "Additive",
        "billboardMode": "Camera",
        "velocityStretchFactor": 0,
        "lengthScale": 1,
        "softParticleFadeDistance": 0.5,
        "hdrIntensity": 1,
        "killBelowFloor": false
      },
      "pointLight": {
        "glowRadius": 5,
        "color": [1, 1, 1],
        "intensity": 1,
        "intensityOverTime": [[0, 1], [1, 0]],
        "castShadows": true
      }
    }
  ],
  "timelineEvents": [
    { "time": 0.5, "eventName": "explode", "targetNodeIndex": 0, "state": null, "notify": false }
  ],
  "interactionEvents": [],
  "states": [],
  "initialState": null,
  "stopState": null
}
```

#### 字段补充说明

- **根节点**：`nodes` 必须非空；`defaultDuration` 必须有限且 `>= 0`。
- **节点层级（`EffectNodeSpec`）**：`parentIndex` 必须为 `-1`（挂在根节点下）或严格小于当前节点索引 `[0, i)`，以此从结构上禁止循环父子引用。若不写 `localRotation`（JSON 支持四元数或 `[x,y,z,w]`），可用 `localYawDegrees` 绕世界 `+Y` 旋转。
- **节点深度遮罩（`EffectNodeSpec.DepthMask`）**：JSON 使用 `"depthMask"`，XML 使用 `<depthMask>`，默认值为 `None`。`NorthBehindReference` 仅在原版正俯视 2D 相机下生效：节点粒子和 Ribbon 中世界 Z 大于参考 Z（北侧）的部分，在 `Projectile` 层进行遮挡测试，该层紧邻 `Pawn` 层下方，因此参考位置上的施法者和其他 Pawn 层物体会遮住这些部分。参考 Z 上及其南侧的部分照常绘制在 `MoteOverhead` 层，覆盖施法者。此遮罩未经验证便假定 Pawn 会写入场景深度。只有带发射器或 Ribbon 的 `GroundXZ` 节点可以使用；资产校验会拒绝 `Vertical3D` 节点和仅有扭曲的节点。IsoRim 等倾斜相机会忽略遮罩，使用真实几何和深度进行遮挡。参考值见下文 `LumenPlayRequest.DepthReferenceZ`。
- **标量曲线（`sizeOverLifetime` / `intensityOverTime`）**：可写为单数值（常量）、数组 `[[time, value], ...]`，或对象 `{ "keys": [...], "multiplier": 1 }`。关键帧也可写为 `[time, value, inTangent, outTangent]`。时间必须有限且非递减；粒子曲线的时间是归一化寿命 `[0,1]`，点光曲线的时间是从节点激活起算的秒数，且不小于 0。

  值和切线必须有限；切线是每单位曲线时间的变化率。不同时间之间采用三次 Hermite 插值，结果再乘以 `multiplier`。

  时间可以重复两次或更多次。若所有关键帧时间相同，任意时刻均取最后一个值。否则，`t <= first` 取首值，`t >= last` 取末值；在内部重复时间处，左极限是该组第一个值，恰好到达时取该组最后一个值，此后从该值向下一关键帧插值。首个时间恰好重复时仍取首值，因此不能将整个规则称为右连续。

  例如 `[[0, 0], [0.5, 1], [0.5, 2], [0.5, 3], [1, 4]]`：接近 `0.5` 的左极限为 `1`，在 `0.5` 时为 `3`，随后从 `3` 向 `4` 插值。两个重复帧同样适用该规则。来源：[RimUnity `AnimationCurve.cs:23,30-35`，固定版本 `45ca90987f7d3721715b45c021cab986ee14c468`](https://github.com/chezhou9413/RimUnity/blob/45ca90987f7d3721715b45c021cab986ee14c468/Source/RimUnity/Animation/AnimationCurve.cs#L23-L35)。

  粒子尺寸曲线由 L1 和 L2 使用相同的 64 点查找表（LUT）：采样点为 `i/63`（`i = 0…63`），包含两端，再对相邻样本插值。阶跃可能在宽度为 `1/63` 的采样区间内被平滑，不能保证精确保留。点光曲线按秒直接求值，不使用该粒子查找表。
- **材质颜色**：`materialTint` 默认为 `(1,1,1,1)`，与 `startColor` 和渐变遵循上述颜色范围；`colorSpace` 为 `Stored`（默认）或 `Linear`。令 `vertex = startColor × gradient`。Stored 的 RGB 为 `vertex × tint × texel`；Linear 的 RGB 为 `E(vertex × D(tint) × (贴图为 sRGB ? D(texel) : texel))`。`vertex` 不解码。标量增益 `g = hdrIntensity × intensity` 在材质颜色转入本帧混合空间之后才乘到 RGB 上（Legacy 为 `g × rgb`，Linear 混合空间为 `g × D(rgb)`），不经过任何 sRGB 传递函数放大或压缩；`D` / `E` 分别为 sRGB 解码 / 编码，在非负值上延伸至大于 1，不截断。alpha 始终为三个原始 alpha 的乘积，再应用软粒子覆盖度和混合模式要求的预乘。逐分量计算中，`D(x) = x/12.92`（`x <= 0.04045`），否则为 `((x+0.055)/1.055)^2.4`；`E(x) = 12.92*x`（`x <= 0.0031308`），否则为 `1.055*x^(1/2.4)-0.055`。依据 RimUnity 固定版本 `45ca90987f7d3721715b45c021cab986ee14c468` 的 `Source/Shared/ShaderColorSpace.cs:69-103,122-134`。此处只描述材质计算，不改变玩家混合空间。
- **Mesh 粒子（`billboardMode: "Mesh"`）**：每个粒子绘制 `meshKey` 指定的网格，L1 和 L2 规则相同。`meshKey` 必填，且须在资产加载前用 `LumenMeshRegistry.Register(string key, LumenMeshGeometry geometry)` 注册（命名空间 `RimLumen.Core.Assets`，主线程调用）；缺失或未注册的键直接拒绝资产，不回退到其他网格。非 `Mesh` 发射器写 `meshKey` 或 `meshAlignment` 同样拒绝。已播放的发射器保留解析时的网格，重复注册同一键只影响之后的播放。

  网格只有位置、UV 和三角形索引，不受光照。顶点数为 3～1024，索引数为 3～4096 且是 3 的倍数。每个 Mesh 模式发射器（任意层级）还需同时满足 `maxParticles × 网格顶点数 ≤ 65,536`（`LumenMeshGeometry.MaxEmitterVertices`）和 `maxParticles × 网格索引数 ≤ 262,144`（`LumenMeshGeometry.MaxEmitterIndices`），任一超出即在解析期拒绝资产。运行期 L1 一帧内所有可见 Mesh 发射器合计最多 4,194,304 个顶点、16,777,216 个索引；超出预算的发射器当帧不绘制，模拟照常推进，回到预算内即恢复，并以黄字警告提示（最多每 10 秒一次）。`LumenMeshRegistry.LoadObj(string filePath)` 用 Waylith `ObjMeshLoader` 读取 `.obj` 文件并返回几何体，不注册。读取结果遵循 Waylith 的 OBJ 约定：X 取反、绕序反转、多边形三角化，缺少 `vt` 的顶点 UV 为 `(0,0)`。

  网格坐标乘以粒子当前全宽，即 1 个网格单位等于粒子宽度；网格 UV 映射到当前序列帧格子内。未设置 `textureKey` 时网格按实心绘制，不使用圆斑的径向衰减。v1 只支持单一网格、统一尺寸、无逐粒子旋转；`meshes`、`meshWeights`、`meshDistribution`、`pivot`、`flip`、`startSize3D`、`startRotation3D` 和 `rotationOverLifetime` 会按字段名拒绝。

  `meshAlignment` 决定网格 X/Y/Z 对应的世界轴，省略时为 `Horizontal`：

  - `Horizontal`：网格 X 对应世界 +X，Y 对应世界 +Z（北），Z 对应世界 −Y，与 `Horizontal` 面片的基向量相同。
  - `Camera`：使用相机面片的右、上轴，Z 为两者叉积。
  - `Vertical`：使用 `Vertical` 面片的轴。
  - `Local`：使用节点的世界旋转。
  - `Velocity`：网格 +Z 指向粒子当前速度，+Y 尽量接近世界上方；速度为 0 时保留世界轴。方向每帧随速度更新，等同 Unity `renderer.alignment = Velocity`，不是 `shape.alignToDirection`；不支持出生时固定的朝向。

  原版正俯视 2D 相机下，各对齐方式先在 3D 中求出朝向，再压平到 `MoteOverhead` 层，只保留 XZ 投影。
- **渐变（`colorOverLifetime`）**：支持颜色数组（单色常量）或停靠点数组 `[[time, [r,g,b,a]], ...]` 或对象 `{ "stops": [{ "time": 0, "color": [r,g,b,a] }] }`，要求 `time` 严格递增。
- **`pointLight`**：JSON 下颜色键为 `color`（RGBA），半径键为 `glowRadius`（单位：地图格）。点光是纯视觉光池，不写入原版 `GlowGrid`，不影响心情、种植和工作速度。圆心取节点世界位置在地面上的投影，节点高度 Y（离地格数）决定它投出的高度阴影有多长，见第七章第 4 节。地下的光源（Y < 0）按放在地面上处理。引擎不设最低高度：Y = 0 的光源贴着地面，所有有高度的物体都会投出延伸至光池边缘、沿地面淡出的阴影。想要短阴影就抬高节点；灯具类效果光推荐 Y 为 1～2 格（原版墙高 1 格）。半径 `R = glowRadius`，衰减公式为 `w = (1 - (d/R)^2)^2`，在 `d >= R` 处精确为 `0`。各光源项 `L = color × intensityOverTime × w` 在重叠处线性相加，总和只作用一次：场景变为 `scene × (1 + C(ΣL))`，其中 `C` 在峰值不超过 1 时为恒等，超过后峰值保持 1 并沿色相趋白，因此重叠处最多提亮 2 倍。绘制在原版光照层之后，迷雾、黑暗和屋顶照常覆盖。推荐 `intensity`：常亮灯具 `0.5–1.2`，短促强闪光 `1.0–2.0`；不要把原版 `GlowGrid` 的 `3.6` 尺度照搬到视觉光池上。光池每帧跟随节点。`intensity` 和曲线关键帧值须有限且 `>= 0`，无上限；有效强度 `<= 0` 时不绘制。`overlightRadius` 已移除，JSON 和 XML 解析均直接拒绝。光池会被墙、门和掩体遮挡，掩体遮挡按贴图生成，见第七章第 4 节。每个特效点光支持布尔资产字段 `castShadows`（JSON 为 `"castShadows"`、XML 为 `<castShadows>`、C# 为 `PointLightSpec.CastShadows`，默认 `true`，无运行时设置 API）：为 `true` 时受墙、门、岩石、掩体遮挡，并在光影包及设置全局 `objectShadows` 开启时投射物体轮廓阴影；设为 `false` 时完全不读遮挡图也不生成物体阴影或占用阴影通道，不受遮挡且不投影（即使全局 `objectShadows` 开启）。原版发光体与接管太阳无此字段，固定投影，仅受全局 `objectShadows` 控制。原版日影/月影（`SunShadow` 3170、`SunShadowFade` 3175）落在光池里时只压掉日光：阴影乘数由 `c` 改为逐通道 `(c+L)/(1+L)`，`L` 为该像素压缩后的光池项；没有光池的像素与原版逐像素一致。只替换原版材质加原版着色器的阴影绘制，其他模组替换过的阴影（如 RimIris 水面阴影）保持原样并记录一次警告。已知近似：光池把画面提亮到顶处阴影恢复偏少；3101 之后画的折射、加色和雾会一起被提亮；原版灯光不分离；HDR 粒子/泛光层与 IsoRim 3D 阴影不覆盖。需要游戏逻辑光时，见第七章第 3 节的 `CompRimLumenLogicalLight`。
- **力场 `strength`**：JSON、XML 与 C# 均须显式提供；省略时拒绝资产，不使用默认值。
- **`timelineEvents` / `states` / `initialState` / `stopState`**：见下一节「状态机」。
- **粒子密度设置**：公开 setter `RimLumenRenderHost.ParticleDensityScale` 接受范围为 `0.1`～`1.0`；范围外的有限值静默截到边界，不记录日志，NaN 和正负无穷抛出 `ArgumentOutOfRangeException`。设置滑条连续取值，显示时四舍五入为整数百分比。密度 `1` 精确；截断后的密度为 `d` 时，脉冲有效密度为 `floor(d * 65536) / 65536`。
- **粒子密度与脉冲**：每个发射器保存独立的 `Int64` 累积量 `a`，初值为 `0`，单位为 `1/65536` 粒子。先计算 `q = floor(density * 65536)`；每次非零脉冲依次计算 `a += count * q`、`n = ceil(a / 65536)`（用整数运算）和 `a -= n * 65536`。`n` 是本次请求预算，`a <= 0` 且可以为负。有效密度为 `floor(density * 65536) / 65536`，永不高于设定值；密度为 `1` 时精确，不使用 `0.999` 阈值。

  密度为 `0.25` 时，连续四次 `count = 1` 的预算为 `1, 0, 0, 0`；连续八次总计为 `2`。连续两次 `count = 7` 的预算为 `2, 2`。密度为 `0.1` 时，`q = 6553`，十次 `count = 1` 累计 `65530`，总请求为 `1`；密度为 `0.2` 时，五次 `count = 1` 的总请求为 `1`。累计请求预算按有效密度计算，为 `ceil(sum(count * q) / 65536)`。预算不是实际存活粒子数或 GPU 粒子计数：容量或空闲槽位不足时，丢弃的请求不会补发。`rateOverTime` 须有限且非负，没有额外速率上限。容量准入前使用宽数值累计有限的连续发射预算 `rate × dt` 和全部跨过的、通过概率判定并按密度缩放的脉冲；超过 Int32 范围属于普通容量丢弃，不因预算范围抛异常。即使没有空闲槽位，仍对全部计划发生次数抽取概率，并对通过的次数更新密度余量。

  普通发射器的脉冲在 CPU 侧入队时计算；GPU 子发射器目标将事件与显式脉冲的密度余量保存在 GPU，显式请求保留入队时的密度。`Play`、显式 `Restart` 和 `GoTo` 状态重新进入会将 `a` 重置为 `0`；循环回绕不会重置。例如，密度为 `0.25` 时，每个循环一次 `count = 1`，八个循环的总请求为 `2`。连续发射率使用独立的 `double` 小数余量，向下取整并保留余数；运行时 `rate` 倍率不缩放脉冲。

### 4. 状态机（`states`）

一个特效由若干命名状态组成，同一时刻只播放一个状态。状态可以按时长自动推进，也可以由 C# 切换，并把关键时刻回调给 C#。

**不写 `states` 时**，整个特效是一个隐式状态：包含全部节点，时长 `defaultDuration`。只要有一个发射器 `looping: true`，这个状态就一直循环到被 `Stop`；否则到时停止新发射，粒子与点光清空后句柄自动死亡并触发 `Finished`。隐式状态没有名字，不触发 `StateChanged`。

**`states[]` 字段**：

| 字段 | 默认 | 含义 |
| --- | --- | --- |
| `name` | 必填 | 状态名，在本资产内唯一 |
| `nodes` | `[]` | 本状态发射的节点名列表；同名节点都属于本状态。一个节点可属于多个状态，也可不属于任何状态 |
| `duration` | `defaultDuration` | 状态时长（秒，`>= 0`） |
| `loop` | `false` | `true` 时状态永不自行结束，`duration` 是它的时间轴事件周期 |
| `next` | `null` | 非循环状态到时进入的状态；为 `null` 时特效到此结束。不能与 `loop` 同时写 |

**根字段**：`initialState` 是播放时进入的状态，默认 `states[0]`；`LumenPlayRequest.InitialState` 可在单次播放时覆盖它。`stopState` 是 `Stop(true)` 进入的收尾状态，它必须能自行结束（不能 `loop`，也不能写 `next`）；不写时 `Stop(true)` 立即开始淡出。

**进入状态**（包括初始状态、`next`、`GoTo`、重入当前状态 `GoTo(current)`，以及 `interactionEvents[].goToState`）时（**即使某个节点在上一个状态中也已经激活，这是有意的设计行为**）：

1. 状态时钟归零，并触发一次 `StateChanged(name)`。
2. 属于该状态的**每一个节点都会从头重启**：
   - 粒子发射计划：`bursts` 的时刻、发射器 `duration`、`rateOverTime` 调度以及共享密度余量/概率随机状态都从进入时刻起算（已发射到空中的粒子继续跑完各自寿命）。L1（CPU）与 L2（GPU）行为一致。
   - 点光与节点特征：`pointLight.intensityOverTime` 曲线时钟（激活时刻 `nodeActivatedAt`）从 `0` 秒重新起算；`distortion` 与 `screenDim` 的 `duration` / `strengthOverTime` 时钟归零重播；`ribbon` 的 `Trail` 清空已有拖尾点并重置时间，`Beam` 重置噪声时钟。
   - 若需要跨状态保持常亮或连续亮度的点光，请将其拆到无需跨状态切换的独立播放句柄，或在单状态内搭配 `SetLightIntensity` / `SetLightColor` 运行时调节。
3. 不属于该状态的节点立即停止激活：粒子发射器停止新发射并让空中粒子跑完寿命；点光在 `0.25s` 内线性淡出；`Trail` 停止采集新点并等待既有点随 `lifetime` 过期；`Beam` 立即停止绘制；`duration > 0` 的 `distortion` / `screenDim` 会继续跑完本轮已启动的 `duration`（`duration == 0` 则立即关闭）。

发射暂停不等于游戏暂停：发射器首次激活后，即使停止新发射，循环和非循环发射器的发射计划时钟仍随时间推进；期间跨过的计划脉冲直接跳过，不补发，已有粒子继续模拟。从未激活的节点仍停在发射时间 0。显式 Restart 重置时钟、密度余量和概率随机状态，保留已接受的待发脉冲。游戏全局暂停仍使用 `dt=0`；`SetParam("rate", 0)` 只暂停连续发射，不影响已编写的脉冲。

一帧跨过多个状态时，按时间顺序处理状态与事件。节点在帧内重启时，内置 L1/L2 发射计划只推进从最后一次重启到帧末的时间；已有粒子仍按整帧时间移动和老化。扭曲和飘带也使用重启后的这段时间。

**`timelineEvents[]` 与状态**：

| 字段 | 默认 | 含义 |
| --- | --- | --- |
| `time` | 必填 | 相对所属状态进入时刻的秒数 |
| `eventName` | 必填 | 事件名，`Trigger` 与 `Notify` 用它 |
| `targetNodeIndex` | `-1` | 非 `-1` 时向该节点补发一次脉冲：`bursts[0].count`，没有 `bursts` 时取整的 `rateOverTime` |
| `state` | `initialState` | 所属状态名；只在该状态播放时按时间触发 |
| `notify` | `false` | `true` 时触发后回调 `ILumenEffectHandle.Notify(eventName)` |

循环状态每过一个 `duration` 周期重新触发一遍它的事件，`time >= duration` 的事件不会按时间触发；`duration` 为 `0` 的循环状态只触发一遍。非循环状态里 `time` 恰好等于 `duration` 的事件仍会触发。

**`interactionEvents[]`（环境交互事件）**：

| 字段 | 默认 | 含义 |
| --- | --- | --- |
| `trigger` | 必填 | `CursorEnter`、`CursorExit`、`CursorStay`、`CursorSwipe` 或 `Explosion`（`LumenInteractionTrigger`） |
| `eventName` | 必填 | 非空事件名；`notify: true` 时传给 `Notify`（`Trigger(name)` 不会触发 `interactionEvents`） |
| `radius` | `0` | 水平地面 XZ 判定半径（单位：地图格）。`Cursor*` 必填有限且 `> 0`；`Explosion` 须有限且 `>= 0`（与爆炸自身外径相加） |
| `anchorNodeIndex` | `-1` | `-1` 取特效当前世界原点 `OriginWorld`（随 `Follow` 更新）；`[0, nodes.Length)` 取对应节点的世界平移中心 |
| `minCursorSpeed` | `0` | 光标最低速度阈值，单位为**屏幕高度 / 真实秒**（`vh/s`）。`CursorSwipe` 必填有限且 `> 0`；其余 `Cursor*` 须有限且 `>= 0`；`Explosion` 必须为 `0` |
| `maxCursorSpeed` | `null` | 光标最高速度上限（`vh/s`，`null` 表示无上限）。`Cursor*` 非 `null` 时须有限且 `>= minCursorSpeed`；`Explosion` 必须为 `null` |
| `holdSeconds` | `0` | `CursorStay` 所需的连续停留秒数（有限且 `>= 0`）；其余 `trigger` 必须保持 `0` |
| `minExplosionStrength` | `0` | `Explosion` 所需的脉冲峰值加速度绝对值下限 `|Strength|`（格/秒²，有限且 `>= 0`）；`Cursor*` 必须保持 `0` |
| `cooldownSeconds` | `0` | 触发后的最小冷却秒数（按句柄时钟推进，有限且 `>= 0`） |
| `state` | `null` | `null` 表示在 `Stop(true)` 之前的任意播放状态生效；非 `null` 仅在该命名状态播放期间生效 |
| `goToState` | `null` | 非 `null` 且未进入 `Stop(true)` 收尾态时，触发瞬间先进入该状态（等同 `GoTo`），随后再执行节点脉冲与 `Notify` |
| `targetNodeIndex` | `-1` | 非 `-1` 时向该节点补发一次脉冲（规则同 `timelineEvents[].targetNodeIndex`） |
| `notify` | `false` | `true` 时触发后回调 `ILumenEffectHandle.Notify(eventName)`，并同步触发带触发器与指针来源信息的 `ILumenEffectHandle.InteractionNotify(LumenInteractionNotification)` |

- **懒采样宿主鼠标**：当当前地图存在声明了 `Cursor*` 事件的存活播放句柄（或 `FollowHostMouse` 持续力源租约）时，宿主在主线程捕获起点采样一次未受 UI 窗口遮挡（`!MouseObscuredNow`）且位于地图边界内的鼠标地面坐标（`Y = 0`），因此纯 `.lumen.json` / XML 资产无需编写 C# 即可响应鼠标。无活动力源且无 `Cursor*` 订阅时，不读取鼠标或窗口状态。
- **屏幕速度单位与指数平滑（EMA）**：光标速度在各向同性的屏幕高度坐标系中计算——屏幕像素位移 `(Δx_px, Δy_px)` 的两个分量均除以当前视口像素高度 `ViewportHeight`（`Screen.height`），即 `v_vh = v_px / ViewportHeight = v_uiPx × UIScale / ViewportHeight`（例如以 `1` 秒纵向划满整个屏幕高度或横向划过等于屏幕高度的距离，速度均为 `1.0`）。该单位与镜头缩放、分辨率和游戏 UI 缩放倍率无关。每个活动指针独立做一阶指数平滑（时间常数 `tau = 0.05 s`，`alpha = 1 - exp(-dt_real / 0.05)`）：首次出现或因 UI 遮挡 / 移出地图后重入的首帧速度为 `0`；`dt_real <= 1e-5 s` 时保持上一帧速度；帧间隔 `dt_real > 0.25 s`（长卡顿或切回窗口）时速度重置为 `0`。
- **五种触发与重置规则**：距离统一按地面水平 `XZ` 计算（忽略节点高度 `Y`）。`CursorEnter` 在活动光标从半径外进入 `d_xz <= radius` 且圈内存在满足 `[minCursorSpeed, maxCursorSpeed]` 的光标时触发一次；`CursorExit` 在所有光标离开半径（离开帧仍在场且速度满足区间，或因 UI 遮挡/出界消失且 `minCursorSpeed == 0`）时触发一次；`CursorStay` 在圈内持续存在速度达标光标满 `holdSeconds` 时触发并清零停留计时（中途不满足立即清零）；`CursorSwipe` 在圈内速度达标的上升沿触发一次，直到光标离开半径或速度跌出区间后才重新武装；`Explosion` 对同地图 `|Strength| >= minExplosionStrength` 且 `d_xz <= pulse.Radius + radius` 的 `Explosion` 通道脉冲求值——`SphericalWave` 在波阵面前沿抵达感应圈（`waveRadius + shellHalfThickness >= d_xz - radius`，近处 `d_xz <= radius + shellHalfThickness` 首帧即达）时触发，径向脉冲在首帧触发，同一脉冲对同一规则最多触发一次。指定了 `state` 的规则在离开该状态时重置进圈/挥砍锁存和停留计时，但保留剩余冷却与已触发脉冲记录；非 `realTime` 句柄在游戏暂停（`dt == 0`）时不推进交互事件。

**加载时校验**（`.lumen.json` 与 XML 在解析时报错，C# `EffectAsset` 在 `Play` 时抛 `InvalidDataException`）：状态名为空或重复；`nodes` 中的名字没有对应节点；时长为负或非有限值；`loop` 与 `next` 同时出现；`next`、`initialState`、`stopState`、事件的 `state` 或 `interactionEvents` 的 `goToState` 指向不存在的状态；`stopState` 是循环状态或带 `next`；零时长状态经 `next` 成环；没有 `states` 却写了 `initialState`、`stopState`、事件 `state` 或 `goToState`；`interactionEvents` 填写了当前 `trigger` 不使用的专属字段或越界节点索引。

#### 示例：龙卷风的生成、持续与消散

```json
{
  "effectId": "Tornado",
  "nodes": [
    { "name": "funnel", "spacePlane": "Vertical3D", "emitter": {
        "maxParticles": 2048, "duration": 2, "looping": true, "rateOverTime": 600,
        "shape": "Cone", "coneAngleDegrees": 8, "startLifetime": 1.6, "startSpeed": 4,
        "forceFields": [ { "kind": "Vortex", "centerOrAxis": [0, 1, 0], "parameters": [1.5, 2, 0], "radius": 3, "strength": 6 } ] } },
    { "name": "debris", "spacePlane": "Vertical3D", "emitter": {
        "maxParticles": 256, "duration": 2, "looping": true, "rateOverTime": 40,
        "shape": "CircleXZ", "shapeExtents": 2, "startLifetime": 1.2, "startSpeed": 2 } },
    { "name": "dust", "emitter": {
        "maxParticles": 512, "duration": 0.5, "bursts": [[0, 300]],
        "shape": "CircleXZ", "shapeExtents": 2.5, "startLifetime": 1.0, "startSpeed": 1 } },
    { "name": "collapse", "spacePlane": "Vertical3D", "emitter": {
        "maxParticles": 512, "duration": 0.5, "bursts": [[0, 400]],
        "shape": "Sphere", "startLifetime": 1.0, "startSpeed": 6 } }
  ],
  "states": [
    { "name": "spawn", "nodes": ["dust", "funnel"], "duration": 1.5, "next": "sustain" },
    { "name": "sustain", "nodes": ["funnel", "debris"], "duration": 2, "loop": true },
    { "name": "collapse", "nodes": ["collapse"], "duration": 1.2 }
  ],
  "initialState": "spawn",
  "stopState": "collapse",
  "timelineEvents": [
    { "time": 1.0, "eventName": "touchdown", "state": "spawn", "notify": true },
    { "time": 0.5, "eventName": "gust", "state": "sustain", "targetNodeIndex": 1 },
    { "time": 0.3, "eventName": "impact", "state": "collapse", "notify": true }
  ]
}
```

```csharp
ILumenEffectHandle tornado = RimLumenApi.PlayAtCell("Author.MyMod:Tornado", map, cell);
tornado.Notify += name =>
{
    if (name == "touchdown") StartDamagingCells();   // 生成 1.0s 时漏斗触地
    if (name == "impact") ScatterDebris();           // 消散 0.3s 时碎片落地
};
tornado.Finished += StopDamagingCells;
// ……风暴结束时：
tornado.Stop();                                      // 进入 collapse，播完 1.2s 后淡出
```

逐步状态变化：

| 时刻 | 状态 | 发生了什么 |
| --- | --- | --- |
| `0` | `spawn` | `StateChanged("spawn")`；`dust` 喷出 300 粒，`funnel` 开始发射，`debris` 不发射 |
| `1.0` | `spawn` | `touchdown` 触发 `Notify("touchdown")` |
| `1.5` | `sustain` | 到时进入 `next`：`StateChanged("sustain")`；`funnel`、`debris` 从头开始发射计划，`dust` 停止新发射 |
| `2.0`、`4.0`…… | `sustain` | 每个 2s 周期的第 0.5s 触发 `gust`，向 `debris` 补发 40 粒 |
| 调用 `Stop()` | `collapse` | `StateChanged("collapse")`；`collapse` 喷出 400 粒，漏斗与碎片停止新发射；此后指向已声明状态的 `GoTo` 被忽略；未声明状态仍报错 |
| `Stop` 后 `0.3s` | `collapse` | `Notify("impact")` |
| `Stop` 后 `1.2s` | 淡出 | 停止新发射，点光淡出，粒子跑完寿命 |
| 最后一粒消失 | 已结束 | `IsAlive == false`，触发 `Finished` |

---

## 四、资产格式 2：XML `LumenEffectDef`

可在任意模组 `Defs/**/*.xml` 中定义 `RimLumen.Core.Assets.LumenEffectDef`，除以下四处字段命名跟随环世界 XML 习惯外，其余默认行为与 `.lumen.json` 一致：

1. **ID**：使用 `<defName>`，同样会同时注册裸短名与 `<packageId>:<defName>`。
2. **节点字段**：额外提供 `<heightOffset>`（会累加到 `localPosition.y`），`localScale` 为单个浮点标量，不提供 `localRotation` 四元数（用 `<localYawDegrees>`）。
3. **点光键名**：使用 `<radiusCells>`（对应 JSON 的 `glowRadius`）、`<color>`（原始浮点语法 `(r, g, b)` 或 `(r, g, b, a)`）、`<intensity>`、`<castShadows>`（布尔，默认 `true`）与 `<intensityOverTime>`。曲线直接包含 `<li>` 关键帧，每项可写 `<time>`、`<value>`、`<inTangent>` 和 `<outTangent>`；两个切线默认 0。XML 曲线没有 `multiplier` 字段。
4. **列表字段**：`<states>`、`<timelineEvents>`、`<interactionEvents>` 与状态的 `<nodes>` 用 `<li>` 列表；状态字段为 `<name>`、`<nodes>`、`<duration>`、`<loop>`、`<next>`，时间轴事件字段为 `<time>`、`<eventName>`、`<targetNodeIndex>`、`<state>`、`<notify>`，环境交互事件（`LumenInteractionEventXml`）字段为 `<trigger>`、`<eventName>`、`<radius>`、`<anchorNodeIndex>`、`<minCursorSpeed>`、`<maxCursorSpeed>`、`<holdSeconds>`、`<minExplosionStrength>`、`<cooldownSeconds>`、`<state>`、`<goToState>`、`<targetNodeIndex>`、`<notify>`；根上另有 `<defaultDuration>`、`<initialState>`、`<stopState>`。含义与默认值同上一节「状态机」。

XML 发射器使用 `<colorSpace>` 和 `<materialTint>`，默认分别为 `Stored` 和 `(1,1,1,1)`。XML 的 `<startColor>`、渐变停靠点 `<color>`、`<materialTint>` 和点光 `<color>` 使用带括号的原始浮点分量：三分量时 alpha 为 1，四分量时保留给定值，不按字节颜色解释。格式错误或分量数错误会报告资产和字段。

旧键同样被拒绝：`<startColorLinear>` 改名为 `<startColor>`；渐变停靠点 `<rgbaLinear>`、点光 `<colorLinear>` / `<colorRgb>` 改名为 `<color>`；`<bloomWeight>` 与 `<hdrMultiplier>` 已移除。

```xml
<Defs>
  <RimLumen.Core.Assets.LumenEffectDef>
    <defName>MyTorchBurst</defName>
    <nodes>
      <li>
        <name>sparks</name>
        <spacePlane>Vertical3D</spacePlane>
        <heightOffset>0.3</heightOffset>
        <emitter>
          <preferredTier>L2_GpuCompute</preferredTier>
          <maxParticles>1500</maxParticles>
          <duration>1.5</duration>
          <rateOverTime>400</rateOverTime>
          <startLifetimeMin>0.5</startLifetimeMin>
          <startLifetimeMax>1.1</startLifetimeMax>
          <startSpeedMin>3</startSpeedMin>
          <startSpeedMax>6</startSpeedMax>
          <startSizeMin>0.15</startSizeMin>
          <startSizeMax>0.3</startSizeMax>
          <hdrIntensity>5</hdrIntensity>
          <killBelowFloor>false</killBelowFloor>
          <shape>Cone</shape>
          <coneAngleDegrees>22</coneAngleDegrees>
          <forceFields>
            <li>
              <kind>GravityDrag</kind>
              <centerOrAxis>(0, -1, 0)</centerOrAxis>
              <parameters>(0.6, 0, 0)</parameters>
              <strength>8</strength>
            </li>
          </forceFields>
        </emitter>
        <pointLight>
          <color>(1, 0.55, 0.15, 1)</color>
          <radiusCells>6</radiusCells>
          <intensity>1.4</intensity>
        </pointLight>
      </li>
    </nodes>
    <timelineEvents>
      <li>
        <time>0.75</time>
        <eventName>peak</eventName>
        <notify>true</notify>
      </li>
    </timelineEvents>
  </RimLumen.Core.Assets.LumenEffectDef>
</Defs>
```

以下两个片段补充展示了**烟雾随寿命尺寸放大与淡出**，以及 **`<distortion>` 与 `<screenDim>`** 在 XML 中的完整写法：

```xml
<!-- 示例 A：粒子尺寸与颜色/透明度随寿命变化（AlphaBlend 烟雾淡出） -->
<Defs>
  <RimLumen.Core.Assets.LumenEffectDef>
    <defName>MySmokeFade</defName>
    <defaultDuration>3.0</defaultDuration>
    <nodes>
      <li>
        <name>smoke</name>
        <spacePlane>Vertical3D</spacePlane>
        <heightOffset>0.2</heightOffset>
        <emitter>
          <maxParticles>128</maxParticles>
          <duration>2.0</duration>
          <looping>false</looping>
          <rateOverTime>24</rateOverTime>
          <startLifetimeMin>1.8</startLifetimeMin>
          <startLifetimeMax>2.6</startLifetimeMax>
          <startSpeedMin>0.35</startSpeedMin>
          <startSpeedMax>0.65</startSpeedMax>
          <startSizeMin>0.35</startSizeMin>
          <startSizeMax>0.55</startSizeMax>
          <startColor>(0.55, 0.55, 0.58, 0.45)</startColor>
          <blendMode>AlphaBlend</blendMode>
          <shape>Cone</shape>
          <coneAngleDegrees>14</coneAngleDegrees>
          <sizeOverLifetime>
            <li><time>0</time><value>0.6</value></li>
            <li><time>0.5</time><value>1.25</value></li>
            <li><time>1</time><value>1.8</value></li>
          </sizeOverLifetime>
          <colorOverLifetime>
            <li><time>0</time><color>(1, 1, 1, 0)</color></li>
            <li><time>0.2</time><color>(1, 1, 1, 1)</color></li>
            <li><time>1</time><color>(1, 1, 1, 0)</color></li>
          </colorOverLifetime>
        </emitter>
      </li>
    </nodes>
  </RimLumen.Core.Assets.LumenEffectDef>
</Defs>
```

```xml
<!-- 示例 B：在 XML 中组合 Distortion（RingWave 冲击波）与 ScreenDim（全屏压暗）节点 -->
<Defs>
  <RimLumen.Core.Assets.LumenEffectDef>
    <defName>MyShockwaveAndDim</defName>
    <defaultDuration>1.0</defaultDuration>
    <nodes>
      <li>
        <name>shockwave</name>
        <distortion>
          <kind>RingWave</kind>
          <radius>6</radius>
          <strength>0.45</strength>
          <thickness>0.75</thickness>
          <speed>12</speed>
          <duration>0.6</duration>
          <strengthOverTime>
            <li><time>0</time><value>1</value></li>
            <li><time>0.6</time><value>0</value></li>
          </strengthOverTime>
        </distortion>
      </li>
      <li>
        <name>dim</name>
        <screenDim>
          <strength>0.5</strength>
          <duration>0.8</duration>
          <strengthOverTime>
            <li><time>0</time><value>0</value></li>
            <li><time>0.12</time><value>1</value></li>
            <li><time>0.8</time><value>0</value></li>
          </strengthOverTime>
        </screenDim>
      </li>
    </nodes>
  </RimLumen.Core.Assets.LumenEffectDef>
</Defs>
```

> 提示：`<distortion>` 不同 `<kind>` 未使用的字段必须保持 `0`（例如 `RingWave` 不写 `<frequency>`，`HeatHaze` 不写 `<thickness>` 与 `<speed>`），详见第五章第 4 节。

---

## 五、枚举与物理力场参考

### 1. 粒子系统枚举（`RimLumen.Core.Contracts`）

- **`LumenParticleTier`**：`External`（外部兼容播放器）/ `L1_NativeCpu`（原生 CPU 模拟，适合读取游戏状态、做视觉或声音反馈的小型粒子系统；粒子从不修改游戏逻辑；画面比主线程状态晚一帧）/ `L2_GpuCompute`（Vulkan Compute 模拟，默认，适合大数量与力场粒子）。两层都由 `preferredTier` 显式选择。
- **`LumenShapeKind`**：`Point`（0）、`Sphere`（1）、`CircleXZ`（2）、`Cone`（3）、`Box`（4）、`SphereShell`（5）、`Hemisphere`（6）、`HemisphereShell`（7）、`CircleEdgeXZ`（8）、`ConeShell`（9）、`ConeVolume`（10）、`ConeVolumeShell`（11）、`SingleSidedEdge`（12）、`BoxShell`（13）、`BoxEdge`（14）、`Donut`（15）、`Rectangle`（16）。
- **`LumenBlendMode`**：`Additive`（0，推荐发光与火焰）/ `AlphaBlend`（1，烟雾与水雾）/ `Premultiplied`（2）。
- **`LumenDepthMask`**：`None`（`0`，默认）/ `NorthBehindReference`（`1`，原版正俯视 2D 相机下在 `Projectile` 层测试参考线北侧的遮挡）。
- **`LumenBillboardMode`**：`Camera`（0，面向相机）/ `Horizontal`（1，水平贴地面片）/ `StretchedVelocity`（2，按速度方向拉伸，配合 `VelocityStretchFactor` 与 `LengthScale`）/ `Mesh`（3，每个粒子绘制一个注册网格，见第三章「Mesh 粒子」）/ `Vertical`（4）/ `Local`（5）。
- **`LumenMeshAlignment`**：`Camera`（0）/ `Horizontal`（1，默认）/ `Vertical`（2）/ `Local`（3）/ `Velocity`（4），仅用于 `billboardMode` 为 `Mesh` 的发射器。
- **`LumenEnvironmentChannel`**：`[Flags]` 位掩码：`None`（`0`）、`Explosion`（`1`）、`Cursor`（`2`）。
- **`LumenEnvironmentForceShape`**：`HorizontalRadial`（`0`，地面 XZ 线性衰减）/ `SphericalRadial`（`1`，三维球面线性衰减）/ `SphericalWave`（`2`，向外扩张的三维球壳波，仅用于瞬态脉冲）。
- **`LumenInteractionTrigger`**：`CursorEnter`（`0`）/ `CursorExit`（`1`）/ `CursorStay`（`2`）/ `CursorSwipe`（`3`）/ `Explosion`（`4`）。
- **`LumenCursorSourceKind`**：`None`（`0`，非指针事件如 `Explosion`）/ `HostMouse`（`1`，宿主真实鼠标）/ `ModCursor`（`2`，模组通过 `CreateCursor` / `CreateEnvironmentSource` 创建的自定义世界指针）。

### 形状与概率脉冲

`ShapeExtents` 默认 `(1,1,1)`，单位为格：球 / 半球使用 XYZ 半径，圆 / 圆锥使用 XZ 底面半径，盒体使用 XYZ 半尺寸，`SingleSidedEdge` 使用 X 半长，`Donut` 使用 XZ 主环半径，`Rectangle` 使用 XZ 半尺寸。形状轴为 +Y，半球在 +Y；边沿 X 分布并向 -Z 发射。静态部分圆弧的径向向量为 `(cos θ, 0, -sin θ)`。

| 发射器字段（JSON / XML 使用首字母小写） | 默认 | 有效范围及含义 |
| --- | --- | --- |
| `ConeLength` | 5 | 有限非负格，仅圆锥体积使用 |
| `DonutRadius` | 0.2 | 有限非负格，圆环管半径 |
| `RadiusThickness` | 1 | 有限 `[0,1]`，径向厚度；显式 Shell / Edge 保持表面 / 边缘 |
| `BoxThickness` | `(0,0,0)` | 各分量有限 `[0,1]`，盒壳 / 棱边向内厚度 |
| `ArcDegrees` | 360 | 有限 `[0,360]` 度 |
| `ArcSpread` | 0 | 有限 `[0,1]`，非零时相位量化为 `floor(u/step)*step` |
| `RadiusSpread` | 0 | 有限 `[0,1]`，同样量化，仅用于单边 X 位置 |
| `RandomDirectionAmount`、`SphericalDirectionAmount` | 0 | 各有限 `[0,1]`，分别向独立球面方向及形状中心向外方向混合 |
| `RandomPositionAmount` | 0 | 有限非负格；添加独立均匀体积球形偏移 |

圆锥以 `r=sqrt(lerp((1-RadiusThickness)^2,1,u))` 采样底面，壳用 `r=1`；`d=normalize(radial*sin(angle)*r + +Y*cos(angle))`，位置为 `radial*r*底面半径`。体积形状再加 `d*u*ConeLength/max(0.001,d.y)`。归一化输入长度 `<=1e-5` 时返回零方向，因此可产生静止粒子。盒壳按 `abs(ShapeExtents*ShapeScale)` 的面面积加权，盒棱按长度加权；总权重为零时选择 X 轴。

形状采样后先应用形状局部 TRS，再依次混合随机方向、球向方向、随机位置；方向不受形状缩放。导入的定向形状只在形状局部使用 `R*Rx(+90°)` 和缩放 `(sx,sz,sy)`，不旋转 prefab、世界或力场。L1 / L2 使用相同的形状公式和分布，不承诺同种子的出生粒子逐一相同。上述范围外的原生输入被拒绝，不截断；导入值走 External 并给出字段原因。

`Bursts` 为 `ParticleBurstSpec(Time, Count, Probability=1)[]`：时间为有限秒数且在 `[0, Duration]` 内（包含两端），数量为非负整数，概率有限 `[0,1]`；JSON 的 `probability` 和 XML 的 `<probability>` 可省略，例如 `<li><time>0.5</time><count>100</count><probability>0.5</probability></li>`。C#、JSON 和 XML 都在资产入口校验时间；超过 Duration 时错误指出具体字段，不在 Play 热路径重复校验。共享 CPU 调度器对每个计划发生的脉冲先抽一次概率，接受后才计算密度；拒绝不消耗密度余量，显式 `EmitBurst` 不受概率控制。同一节点种子的 L1 / L2 接受结果一致，服务为每次 Play 和节点分配种子，不提供公开种子，也不承诺跨 Play 重现。Restart 重置计划、余量和概率随机状态，但保留已接受待发脉冲；循环回绕不重置。连续发射及共享定点密度余量规则不变，见上文「粒子密度与脉冲」。

`Vertical` 在 `GroundXZ` 使用 `normalize(cross(worldUp, rawCameraForward))`；正顶视时采用定义好的相机右轴极限、上轴取 +Y，有限但边缘朝向相机而不可见。2D 中站立面片应使用 `Vertical3D`；它直接使用已补偿的相机右 / 上轴，不再做逆 Y 或归一化。`Local` 使用完整世界四元数轴做真实几何投影，`Vertical3D` 显示映射只应用一次；边缘视角允许塌缩，不转向相机。空间平面只有 `GroundXZ=0` 和 `Vertical3D=3`。

### 2. 力场（`ForceFieldSpec` / `ForceFieldKind`）

| 类型（`Kind`） | `CenterOrAxis` | `Parameters` | `Radius` | `Strength` | `Frequency` | 效果说明 |
| --- | --- | --- | --- | --- | --- | --- |
| `GravityDrag` (`0`) | 加速度方向（不自动归一化），如 `(0, 0, -1)` | `x` = 空气阻尼系数 `drag`（`>= 0`，按 `exp(-drag * dt)` 衰减速度） | 不用 | 加速度大小 | 不用 | 施加恒定方向重力并带速度阻尼 |
| `Vortex` (`1`) | 旋转轴方向（默认 `(0, 1, 0)`） | `x` = 向轴心拉力（负值为推离）；`y` = 沿轴上升力 | 有效半径（`<= 0` 表示全图不衰减） | 切向旋转力度 | 不用 | 围绕原点轴线做线性衰减的旋涡旋转 |
| `CurlTurbulence` (`2`) | 不用 | 空间采样偏移量 | 不用 | 湍流扰动振幅 | 噪声空间频率 | 无散度 3D 旋度噪声，制造流体摆动与丝状漂浮 |
| `PointAttractor` (`3`) | 吸引中心位置 | 不用 | 有效半径（`<= 0` 表示全图不衰减） | 吸引力强度（负值排斥） | 不用 | 指向（或背离）目标点做线性距离衰减 |
| `RingWave` (`4`) | 球壳中心 | `x` 扩张速度，`y` 半厚度，均有限且 > 0 | 终止半径，> 0 | 向外加速度，负值向内 | 不用 | 随节点时间扩张的球壳 |

> 注意：`WorldSpaceSimulation == true` 时，力场在世界坐标空间计算（例如顶视角往下掉用 `(0, 0, -1)`）；为 `false` 时在发射器局部空间计算。

---

### 3. 环境力、碰撞与子发射器

以下字段属于 `emitter`，JSON 与 XML 使用小驼峰名称。标志可写 JSON 字符串 `"Explosion, Cursor"` 或 XML `<environmentChannels>Explosion, Cursor</environmentChannels>`；向量分别写 `[x,y,z]` 或 `(x,y,z)`，曲线分别写 `[[time,value], ...]` 或含 `time` / `value` 及可选 `inTangent` / `outTangent` 的 XML `<li>`；切线默认 0。`environmentChannels` 是标志：`None`、`Explosion`、`Cursor`，默认 `Explosion, Cursor`；`environmentForceScale` 为有限非负数，默认 1。原版爆炸（`Explosion.StartExplosion`）与 `RimLumenApi.EmitExplosion` 向所属地图发射 `Explosion` 通道的 `SphericalWave` 脉冲：半径为 `R` 时波速为 `2R` 格/秒，半厚度为 `R/8`，峰值加速度为 `24R × strengthScale`，波心下沉 `R/4`，持续 `0.5` 游戏秒，每张地图最多保留 `8` 条活动脉冲。宿主鼠标默认不施加环境粒子力；持续的鼠标或自定义力源由模组在 C# 中通过 `RimLumenApi.CreateMouseForce`、`CreateCursor` 或 `CreateEnvironmentSource` 按需创建（每张地图最多同时存在 `8` 个活动持续源），也可通过 `EmitEnvironmentPulse` 注入自定义脉冲。`Strength` 为正值时向外排斥、负值向内吸引：`HorizontalRadial` 按地面水平距离 `max(0, 1 - d_xz / R)` 线性衰减（忽略粒子高度 `Y`），`SphericalRadial` 按三维距离 `max(0, 1 - d_xyz / R)` 线性衰减，`SphericalWave` 按球壳权重 `max(0, 1 - |d_xyz - r_w| / h)` 衰减。匹配通道的世界环境力求和并乘以 `environmentForceScale` 后，局部模拟发射器将其逆变换回局部空间；局部变换不可逆（例如零缩放）时，跳过世界环境力和墙碰撞。L1 与 L2 使用完全一致的力公式。

`RingWave` 半径为速度乘以节点重启后的秒数；权重为 `max(0, 1 - abs(distance - waveRadius) / halfThickness)`，超过终止半径后为零。循环回绕不重置节点计时。

`collision` 默认为 `mode: None`、`bounce: 1`、`dampen: 0`、`lifetimeLoss: 0`、`killUnderRoof: false`。`mode` 可为 `None`、`Bounce`、`Kill`；三个数值均有限且在 `[0,1]`。碰撞反射为 `v' = (v - (1+bounce)*dot(v,n)*n)*(1-dampen)`：阻尼同时减少法向与切向速度。每次碰撞扣除总寿命的 `lifetimeLoss`；`killUnderRoof` 独立于 mode。阻挡格使用不可通行判定，视觉碰撞体覆盖格内世界高度 `Y=[0,2]`，粒子按点扫掠，每步最多一次墙接触；上方可飞过。Kill 产生 Collision 再产生 Death，屋顶过期只产生 Death。

`subEmitters` 默认为空。每项的 `trigger` 为 `Death` 或 `Collision`，`targetNodeIndex` 指向另一个带 emitter 的节点，目标的 `rateOverTime` 必须为 0、不能有 `bursts`，且 `preferredTier` 相同；关系图不得有环。`count` 必填且非负，`probability` 默认 1、范围 `[0,1]`，每事件抽一次；`inherit` 默认 `None`，可组合 `Color`、`Size`。子粒子在事件位置出生，继承值乘以自身出生值；容量不足的请求不补发。

#### 粒子拖尾（`emitter.trails` / `ParticleTrailSpec`）

粒子发射器可通过可空的 `trails`（C# `EmitterSpec.Trails`，JSON `"trails"`，XML `<trails>`）为每个粒子生成独立尾迹；省略（`null`）时不分配任何 L1/L2 拖尾缓冲或计算与绘制开销。语义对齐 Unity Shuriken `Trails` 模块（0 = 头部/粒子端，1 = 尾端）：

| 字段 | 默认 | 边界与说明 |
| --- | --- | --- |
| `ratio` | `1` | 有限 `[0, 1]`，出生粒子获得拖尾的比例，按确定性 PRNG 判定。 |
| `lifetime` | `1` | 有限 `> 0`，**占所属粒子寿命的倍率**：每点寿命为 `particleLifetime × lifetime × (sizeAffectsLifetime ? particleSize : 1)`（区别于节点 Ribbon 的秒数）。 |
| `minVertexDistance` | `0.2` | 有限 `> 0`（格），相对上一个记录点至少移动该距离才追加新历史点。 |
| `maxPoints` | `32` | 整数 `[2, 256]`，每条尾迹环形历史点容量（不含实时头部）；写满时覆盖最旧点。 |
| `dieWithParticles` | `true` | `true` 在粒子死亡同帧清除尾迹；`false` 在死亡位置补录末点并冻结尺寸/颜色后脱离粒子，持续老化回缩至消散。 |
| `worldSpace` | `true` | `EmitterSpec.WorldSpaceSimulation == false` 时生效：`true` 在世界空间记录历史点，`false` 随节点局部变换。世界模拟发射器始终在世界空间记录。 |
| `sizeAffectsWidth` / `sizeAffectsLifetime` | `true` / `false` | 是否乘算粒子当前显示尺寸到基准宽度 / 新点寿命。 |
| `inheritParticleColor` | `true` | 是否乘算粒子当前颜色（`StartColor × ColorOverLifetime`）。 |
| `width` | `1` | 有限 `> 0`（格），基准宽度倍率；最终宽度为 `width × widthOverTrail(t) × size`。 |
| `widthOverTrail` | 常数 `1` | 沿尾迹归一化长度 `[0, 1]`（0 = 头，1 = 尾）的 Hermite 曲线，值和倍率有限非负。 |
| `colorOverTrail` / `colorOverLifetime` | 常数白 `(1,1,1,1)` | 存储色渐变：前者按尾迹归一化长度 `[0, 1]`，后者按所属粒子归一化寿命 `[0, 1]`（脱离粒子时冻结在死亡时刻的寿命比；自然耗尽为 `1`）。 |
| `textureKey` / `materialTint` / `colorSpace` | `null` / `(1,1,1,1)` / `Stored` | 拖尾独立纹理、材质 tint 与材质颜色计算空间（`textureKey` 为空时跨宽使用柔和圆盘软边，不复用粒子图集）。 |
| `blendMode` / `textureMode` / `alignment` | `Additive` / `Stretch` / `View` | 混合模式、纹理平铺（`Stretch` / `Tile`）与朝向（`View` / `Ground`）。 |
| `hdrIntensity` / `softParticleFadeDistance` | `1` / `0.5` | 有限 `>= 0` 的独立 HDR 增益与软粒子深度羽化格数。 |

已知边界与资源上限：

- **L2 GPU 池容量与溢出回收规则**：首个启用 `trails` 的 L2 发射器按需懒分配固定全局池（`32,768` 条尾迹头 / `524,288` 个点 / `32,768` 条粒子映射，共约 18.625 MB 显存，全部释放并空闲 30 秒后回收）；耗尽时抛出 `ParticlePoolExhaustedException` 并使本次 `Play` 节流警告后返回空句柄。当 `dieWithParticles = false` 时，每个发射器按 `clamp(1 + ceil(lifetime), 2, 4)` 申请多倍头槽（Bank 0 专属于当前槽位粒子的在役/最新尾迹，Bank 1..N-1 为溢出区）：先尝试自身 Bank 0 与自身溢出槽，再在溢出区线性探测最多 **64**（`MaxLinearProbe = 64`）个槽位；若溢出区全部写满，则确定性回收自身 Bank 0 中旧脱离尾迹的头槽，保证新建粒子拖尾不会静默丢失且避免全池扫描阻塞计算管线。
- **地图卸载与非地图渲染帧**：`Map.Dispose` 与 `Stop(false)` 立即清理粒子与全部活跃/脱离尾迹；`LumenCaptureContext.RendersMap == false`（世界地图等非地图帧）期间，L1 与 L2 均照常推进时间、老化与待清理队列，但不提交任何几何或绘制。

纯 JSON 烟花示例（单颗火箭粒子借助重力抛物线升至 10 格顶点，依靠 `trails` 拖出尾迹，寿命归零时通过 `Death` 子发射器引爆主星与核心闪光，无需任何 C# `Follow`）：

```json
{
  "effectId": "Examples.Firework.ParticleTrail",
  "defaultDuration": 3.2,
  "nodes": [
    {
      "name": "rocket",
      "spacePlane": "Vertical3D",
      "localPosition": [0, 0.35, 0],
      "emitter": {
        "preferredTier": "L2_GpuCompute",
        "maxParticles": 4,
        "duration": 1.0,
        "looping": false,
        "worldSpaceSimulation": true,
        "rateOverTime": 0,
        "bursts": [[0, 1]],
        "shape": "Point",
        "startLifetime": 1.0,
        "startSpeed": 19.3,
        "startSize": 0.16,
        "startColor": [1.0, 0.96, 0.82, 1.0],
        "hdrIntensity": 5.0,
        "forceFields": [
          { "kind": "GravityDrag", "centerOrAxis": [0, -1, 0], "parameters": [0, 0, 0], "radius": 0, "strength": 19.3 }
        ],
        "trails": {
          "ratio": 1.0,
          "lifetime": 0.65,
          "minVertexDistance": 0.06,
          "maxPoints": 64,
          "dieWithParticles": false,
          "width": 0.9,
          "widthOverTrail": [[0, 1.0], [1, 0.0]],
          "colorOverTrail": [
            [0.0, [1.0, 0.96, 0.82, 1.0]],
            [0.35, [1.0, 0.70, 0.28, 0.85]],
            [1.0, [0.70, 0.16, 0.03, 0.0]]
          ],
          "hdrIntensity": 5.0,
          "softParticleFadeDistance": 0.4
        },
        "subEmitters": [
          { "trigger": "Death", "targetNodeIndex": 1, "count": 900, "probability": 1.0 },
          { "trigger": "Death", "targetNodeIndex": 2, "count": 240, "probability": 1.0 }
        ]
      }
    },
    {
      "name": "apex_burst",
      "spacePlane": "Vertical3D",
      "emitter": {
        "preferredTier": "L2_GpuCompute",
        "maxParticles": 1000,
        "duration": 1.3,
        "looping": false,
        "worldSpaceSimulation": true,
        "rateOverTime": 0,
        "killBelowFloor": true,
        "shape": "Sphere",
        "shapeExtents": [0.18, 0.18, 0.18],
        "startLifetimeMin": 1.1,
        "startLifetimeMax": 2.1,
        "startSpeedMin": 6.0,
        "startSpeedMax": 14.5,
        "startSizeMin": 0.09,
        "startSizeMax": 0.22,
        "startColor": [1, 1, 1, 1],
        "hdrIntensity": 8.0,
        "billboardMode": "StretchedVelocity",
        "velocityStretchFactor": 0.12,
        "forceFields": [
          { "kind": "GravityDrag", "centerOrAxis": [0, -1, 0], "parameters": [0.55, 0, 0], "radius": 0, "strength": 5.4 }
        ],
        "collision": { "mode": "Bounce", "bounce": 0.4, "dampen": 0.25, "lifetimeLoss": 0.15, "killUnderRoof": true }
      }
    },
    {
      "name": "sparkle_core",
      "spacePlane": "Vertical3D",
      "emitter": {
        "preferredTier": "L2_GpuCompute",
        "maxParticles": 300,
        "duration": 1.35,
        "looping": false,
        "worldSpaceSimulation": true,
        "rateOverTime": 0,
        "shape": "Sphere",
        "shapeExtents": [0.30, 0.30, 0.30],
        "startLifetimeMin": 0.5,
        "startLifetimeMax": 1.0,
        "startSpeedMin": 0.6,
        "startSpeedMax": 3.8,
        "startSizeMin": 0.14,
        "startSizeMax": 0.32,
        "startColor": [1, 1, 1, 1],
        "hdrIntensity": 12.0
      }
    },
    {
      "name": "apex_flash",
      "localPosition": [0, 10.0, 0],
      "pointLight": {
        "glowRadius": 9.0,
        "color": [1.0, 0.62, 0.16],
        "intensityOverTime": [[0, 0], [0.97, 0], [1.05, 3.2], [1.50, 1.1], [2.55, 0]]
      }
    }
  ]
}
```

### 4. 扭曲节点

节点的 `distortion` 投影到地面。`kind` 必填，可为 `RingWave`、`Ripple`、`HeatHaze`；`radius` 和 `strength` 必填，有限且大于 0，单位为格。`thickness` 是半宽，`speed` 是格/秒，`frequency` 是每格频率，`duration` 为秒，均默认 0；`strengthOverTime` 是节点重启后秒数上的 Hermite 曲线，端点保持，默认倍率 1，关键帧和倍率有限非负。

| 类型 | thickness | speed | frequency | duration |
| --- | --- | --- | --- | --- |
| `RingWave` | > 0 | > 0 | 0 | > 0 |
| `Ripple` | > 0 | > 0 | > 0 | >= 0 |
| `HeatHaze` | 0 | 0 | > 0 | >= 0 |

未使用字段必须为 0；`duration = 0` 表示节点活动期间持续。屏幕写入与合成见第六章第 5 节。

```json
{ "name": "shock", "distortion": { "kind": "RingWave", "radius": 6, "strength": 0.45, "thickness": 0.75, "speed": 12, "duration": 0.6, "strengthOverTime": [[0, 1], [0.6, 0]] } }
```

```xml
<li><name>shock</name><distortion><kind>RingWave</kind><radius>6</radius><strength>0.45</strength><thickness>0.75</thickness><speed>12</speed><duration>0.6</duration>
  <strengthOverTime><li><time>0</time><value>1</value></li><li><time>0.6</time><value>0</value></li></strengthOverTime>
</distortion></li>
```

### 5. Ribbon 节点

节点可同时包含 `emitter` 和 `ribbon`。`mode` 必填：`Trail` 跟随节点，`Beam` 连接端点。Trail 要求 `lifetime`、`minVertexDistance` 有限且大于 0，`maxPoints > 1`；距离达到阈值时记录点，超容量丢弃最旧点，尾部按寿命截断插值。重启清点；淡出停止后点逐渐过期，立即停止则移除。

Beam 要求 `endLocal`（节点局部坐标）或 `endAtTarget` 恰选一项、`segments >= 1`，`noiseAmplitude` 和 `noiseFrequency` 有限非负；频率为 0 时形状在本次重启内固定。`endAtTarget` 缺少播放目标时抛 `ArgumentException`。Beam 仅在节点活动时绘制。另一模式的字段必须保持 0、null 或 false。

共同字段：`width` 默认 1 且有限大于 0；`widthOverLength` 默认 1，其关键帧和倍率有限非负；`colorOverLength` 默认白色，遵循粒子渐变的颜色契约。归一化长度 0 为头、1 为尾。`hdrIntensity` 默认 1 且有限非负，`textureKey` 默认 null，`blendMode` 默认 `Additive`，`textureMode` 为 `Stretch`（默认）或 `Tile`（每格重复一次），`alignment` 为 `View`（默认）或 `Ground`。`softParticleFadeDistance` 默认 0.5，有限非负。Ribbon 在播放地图的 HDR 层绘制；`Vertical3D` 使用粒子相同的显示投影。

### 6. 全屏压暗节点

节点的 `screenDim` 全屏压暗 queue 3152 合成时位于 RimLumen HDR 层下方的场景，属于纯视觉效果，不改变游戏逻辑。

| 字段 | 默认 | 约束与含义 |
| --- | --- | --- |
| `strength` | 必填 | 有限数，范围 `[0,1]`，满强度时遮住场景的比例。 |
| `duration` | `0` | 有限非负秒数，从节点上次启动或重启起算。`0` 时节点活动期间生效；大于 0 时持续到时间达到 `duration`，即使节点已退激活或 `Stop(true)` 已开始排空。 |
| `strengthOverTime` | 无，按 1 计算 | 按节点上次启动或重启后的秒数采样的 Hermite 标量曲线，端点保持。关键帧时间有限、非负且非递减，值有限非负，切线有限；JSON 曲线的 `multiplier` 有限非负。显式空曲线会被拒绝。 |

单个节点的覆盖率为 `min(1, strength × intensity × strengthOverTime(t))`，`intensity` 是句柄的强度参数；同一地图上可见节点合成为 `1 - Π(1 - a)`，其中 `a` 为各节点覆盖率。仅支持全屏压暗。

压暗作用于 queue 3152 合成时位于 HDR 层下方的内容；之后绘制的原版雾、黑暗遮罩和晚组泛光（第 1～3 组）不受影响。HDR 层效果保留其颜色；自定义 ShaderPack 需要遵循 `scene × (1 - hdr.a) + hdr.rgb` 合成关系才能呈现压暗。

```json
{ "name": "dim", "screenDim": { "strength": 0.6, "duration": 1.5, "strengthOverTime": [[0, 0], [0.3, 1], [1.5, 0]] } }
```

```xml
<li><name>dim</name><screenDim><strength>0.6</strength><duration>1.5</duration>
  <strengthOverTime><li><time>0</time><value>0</value></li><li><time>0.3</time><value>1</value></li><li><time>1.5</time><value>0</value></li></strengthOverTime>
</screenDim></li>
```

---

## 六、C# 运行时接口（`RimLumen.Core.Api`）

> 线程约束：`RimLumenApi` 与 `LumenTextureRegistry` 的所有方法均**必须在游戏主线程调用**。

#### 项目配置与编译指引（.NET 10 SDK）

RimLumen 编译目标为 **`net10.0`**。如果在本机直接运行默认的 .NET 9（或更低）`dotnet` CLI，MSBuild 会报错 `error NETSDK1045: 当前 .NET SDK 不支持面向 .NET 10.0`。**必须使用《环世界》1.7 `Moddev` 目录自带的便携版 .NET 10 SDK** 编译你的模组程序集。

最小可编译 `.csproj`（按本仓库 `Directory.Build.props` 与 `Source/RimLumen.Core/RimLumen.Core.csproj` 实测配置；如需使用 `LumenTextureRegistry.Register` 等 `Waylith.Rendering` 类型，可按同样方式补充引用 `$(GameRoot)/Waylith.dll`）：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <CopyLocalLockFileAssemblies>false</CopyLocalLockFileAssemblies>
    <OutputPath>1.7/Assemblies/</OutputPath>
    <GameRoot Condition="'$(GameRoot)' == ''">E:/SteamLibrary/steamapps/common/RimWorld</GameRoot>
    <RimLumenRoot Condition="'$(RimLumenRoot)' == ''">$(GameRoot)/Mods/RimLumen</RimLumenRoot>
  </PropertyGroup>

  <ItemGroup>
    <Reference Include="RimLumen.Core">
      <HintPath>$(RimLumenRoot)/1.7/Assemblies/RimLumen.Core.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="Assembly-CSharp">
      <HintPath>$(GameRoot)/Assembly-CSharp.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="RimWorld">
      <HintPath>$(GameRoot)/RimWorld.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="UnityStubs">
      <HintPath>$(GameRoot)/UnityStubs.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>
</Project>
```

PowerShell 构建命令：

```powershell
$dotnet = "E:/SteamLibrary/steamapps/common/RimWorld/Moddev/tools/dotnet/dotnet.exe"
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
& $dotnet build MyRimLumenMod.csproj -c Release --nologo /warnaserror
```

### 1. 状态查询与动态资产注册

```csharp
using System.Numerics;
using RimLumen.Core.Api;
using RimLumen.Core.Contracts;
// 若同一文件同时引入了 Verse，用别名避免与 Verse.CurveKey 冲突
using CurveKey = RimLumen.Core.Contracts.CurveKey;

bool ready = RimLumenApi.IsReady;
LumenCapabilities caps = RimLumenApi.Capabilities;
// caps.IsHdrActive / IsSceneDepthAvailable / IsGpuComputeAvailable / MaxGpuParticlesPerFrame

// 动态构造并注册完整特效资产（注册时立刻校验结构；注册后请将资产及其嵌套数组视为不可变）
var bloodSparks = new EffectAsset
{
    EffectId = "Author.MyMod:BloodSparks",
    DefaultDuration = 1.2f,
    Nodes = new[]
    {
        new EffectNodeSpec
        {
            Name = "sparks",
            SpacePlane = LumenSpacePlane.Vertical3D,
            LocalPosition = new Vector3(0f, 0.5f, 0f),
            Emitter = new EmitterSpec
            {
                Name = "sparks",
                PreferredTier = LumenParticleTier.L2_GpuCompute,
                MaxParticles = 128,
                Duration = 1.0f,
                Looping = false,
                WorldSpaceSimulation = false, // 局部模拟：下面配合 Follow 时粒子随目标一起移动
                RateOverTime = 0f,
                Bursts = new[] { new ParticleBurstSpec(Time: 0f, Count: 28) },
                Shape = LumenShapeKind.Sphere,
                ShapeExtents = new Vector3(0.18f, 0.18f, 0.18f),
                StartLifetimeMin = 0.4f,
                StartLifetimeMax = 0.8f,
                StartSpeedMin = 1.5f,
                StartSpeedMax = 3.5f,
                StartSizeMin = 0.08f,
                StartSizeMax = 0.16f,
                StartColor = new Vector4(0.95f, 0.12f, 0.10f, 1f),
                HdrIntensity = 2.5f,
                KillBelowFloor = true,
                SizeOverLifetime = new ScalarCurve(new[]
                {
                    new CurveKey(0f, 1f),
                    new CurveKey(1f, 0f),
                }),
                ColorOverLifetime = new ColorGradient(new[]
                {
                    new ColorStop(0f, new Vector4(1f, 1f, 1f, 1f)),
                    new ColorStop(1f, new Vector4(0.6f, 0.05f, 0.05f, 0f)),
                }),
                ForceFields = new[]
                {
                    new ForceFieldSpec(ForceFieldKind.GravityDrag,
                        CenterOrAxis: new Vector3(0f, -1f, 0f),
                        Parameters: new Vector3(0.8f, 0f, 0f),
                        Radius: 0f,
                        Strength: 6f),
                },
            },
            PointLight = new PointLightSpec(
                GlowRadius: 3.5f,
                ColorRgb: new Vector3(1f, 0.25f, 0.15f),
                IntensityOverTime: new ScalarCurve(new[]
                {
                    new CurveKey(0f, 1.2f),
                    new CurveKey(0.4f, 0f),
                })),
        },
    },
};

RimLumenApi.RegisterEffect(bloodSparks); // 运行时注册或覆盖同 EffectId 的资产
bool exists = RimLumenApi.TryGetEffect("Author.MyMod:BloodSparks", out EffectAsset? asset);
```

### 2. 播放接口

```csharp
// 1. 按格子中心播放（最常用，OriginWorld.Y 自动置 0）
ILumenEffectHandle handle = RimLumenApi.PlayAtCell(
    effectId: "Author.MyMod:Spells/Fireball",
    map: pawn.Map,
    cell: pawn.Position,
    scale: 1f,
    rotationDegrees: 0f,
    realTime: false);

// 2. 按世界坐标播放（注意 Vector3 为 System.Numerics.Vector3；Y 为离地高度格数，贴地传 0f）
ILumenEffectHandle handle2 = RimLumenApi.Play(
    effectId: "MyFireball",
    map: map,
    originWorld: new System.Numerics.Vector3(x, 0f, z),
    scale: 1.2f,
    rotationDegrees: 90f,
    realTime: false);

// 3. 完整请求（朝向目标点 / 每帧动态跟随 / 指定初始状态）
ILumenEffectHandle handle3 = RimLumenApi.Play(new LumenPlayRequest
{
    EffectId = "MyBeam",
    MapIndex = map.uniqueID,
    OriginWorld = startPos,
    TargetWorld = targetPos, // 自动计算朝向 TargetWorld 的 XZ 方位角
    Scale = 1f,
    Follow = (out System.Numerics.Vector3 pos, out float yaw) =>
    {
        if (pawn.Destroyed || !pawn.Spawned)
        {
            pos = default;
            yaw = 0f;
            return false; // 返回 false 时保持最后已知位置（冻结位置而不弹回原点）
        }
        var p = pawn.DrawPos;
        // 贴地跟随时 Y 固定传 0f；切勿直接传 p.y（p.y 是《环世界》2D 绘制排序层高度，不是离地格数）
        pos = new System.Numerics.Vector3(p.x, 0f, p.z);
        yaw = pawn.Rotation.AsAngle;
        return true;
    },
    InitialState = "charge", // 覆盖资产的 initialState；资产未声明该状态时 Play 抛 ArgumentException
    RealTime = false,
});
```

- **关于坐标 Y 与什么时候可以传真实高度**：`Thing.DrawPos.y`、`ToVector3ShiftedWithAltitude(...)` 和 `Altitudes.AltitudeFor(...)` 得到的都是《环世界》的 2D 绘制排序层高度，**绝对不要直接传给 `OriginWorld.Y` 或 `Follow` 返回的 `pos.Y`**。地面固定特效请把 `Y` 设为 `0f`（需要抬高发射口或光源高度时，写在节点自身的 `localPosition.y` 或 XML `<heightOffset>` 上；升空烟花也可直接用纯资产里的初速度、`GravityDrag`、`emitter.trails` 与 `Death` 子发射器写出，无需 C# `Follow`）。只有当**播放原点本身需要紧跟外部空中实体**（例如移动中的飞行投射物、由宿主驱动坐标的悬浮载具）时，才在 `OriginWorld.Y` 或 `Follow` 回调返回的 `pos.Y` 中传入实际的离地格数。
- `LumenPlayRequest.DepthReferenceZ` 以世界格为单位提供遮罩参考 Z。`Play` 将其记录为相对 `OriginWorld` 的 Z 偏移，因此参考线随 `Follow` 移动。节点声明了 `depthMask` 而请求没有参考值时，`Play` 抛出 `ArgumentException`。
- `LumenPlayRequest.InteractionEvents` 可为单次播放附加 `InteractionEventSpec[]` 规则（`Play` 入口一次性校验，违例抛 `ArgumentException`），在资产自身 `InteractionEvents` 之后按顺序求值，无需克隆或修改共享 `EffectAsset`。
- 如果 `EffectId` 不存在，`Play` 返回 `IsAlive == false` 的空句柄，句柄方法无效果；每个服务实例对同一 ID 只记录一次 `Log.Warning`。资产存在但被校验拒绝时也返回空句柄，沿用注册表的校验错误，不追加“未知 ID”警告。

#### 局部模拟（`WorldSpaceSimulation = false`）与 `Follow` 跟随的关系

`Follow` 每帧更新根节点的 `OriginWorld` 与朝向偏航 `RotationDegrees`，但不同节点与模拟空间对 `Follow` 的响应不同：

- **粒子节点 — 世界空间模拟（`WorldSpaceSimulation = true`，默认）**：`Follow` 只移动发射口和节点矩阵；**已经出生的粒子留在世界空间独立飞行**，不会跟着移动目标走（适合移动弹体尾迹、奔跑扬尘）。在原版 2D 相机下，世界空间粒子的 `Vertical3D` 地面锚点锁定在出生帧节点所在的地面 XZ。
- **粒子节点 — 局部空间模拟（`WorldSpaceSimulation = false`）**：粒子坐标和速度保存在节点局部空间，**已发出的粒子也会每帧跟随 `Follow` 一起平移、旋转并随 `Scale` 缩放**（适合护盾罩、角色受击贴身火花、环绕光环）。此时发射器自身的 `ForceFields` 也在节点局部空间求值；世界环境力（`Explosion` / `Cursor`）与墙体碰撞会在节点世界矩阵可逆时自动逆变换回局部空间求值（遇到零缩放等不可逆矩阵时跳过环境力与碰撞）。2D 相机下 `Vertical3D` 锚点跟随节点当前的地面 XZ。
- **非粒子节点**：`pointLight` 光池与 `distortion` 扭曲始终跟随节点当前世界位置；`Ribbon` 的 `Trail` 按节点移动记录历史世界点（头部跟节点、尾部留在原地形成轨迹），`EndLocal` 模式的 `Beam` 随节点一起刚性平移和旋转。

### 3. 句柄控制（`ILumenEffectHandle`）

| 成员 | 作用与注意事项 |
| --- | --- |
| `bool IsAlive` | 播放中或淡出排空期间为 `true`，全部粒子与点光清理完毕后变为 `false`。 |
| `void Trigger(string name)` | 立即触发所有同名时间轴事件（不论所属状态与时间：目标节点脉冲、`Notify`），并让同名节点从头开始发射计划，直到下一次进入状态时重新决定；不改变当前状态。名字无匹配时无效果；淡出后与死亡后无效果。L1 与 L2 行为一致。 |
| `void GoTo(string stateName)` | 立即进入该状态（重入当前状态即重启它）。对绑定资产的句柄，未声明的状态名始终抛 `ArgumentException`，即使已调用 `Stop(true)`、正在排空或已经死亡；声明过的状态只在播放中且未调用 `Stop(true)` 时进入，否则无效果。`Stop(false)` 立即销毁；空句柄的 `GoTo` 始终无效果。 |
| `event Action<string> Notify` | `notify: true` 的时间轴事件或环境交互事件触发时回调事件名（按时间、交互条件或经 `Trigger`）。 |
| `event Action<LumenInteractionNotification>? InteractionNotify` | 当 `notify: true` 的环境交互事件触发时回调，载荷 `LumenInteractionNotification(EventName, Trigger, Cursor)` 携带触发类型与指针来源 `LumenCursorSource`（仅针对交互事件，时间轴事件与 `Trigger` 不触发此事件；无订阅者与无光标时零开销）。 |
| `event Action<string> StateChanged` | 每次进入声明过的状态时回调状态名，包括初始状态。 |
| `event Action Finished` | `IsAlive` 变为 `false` 时回调一次，无论原因（播完、`Stop`、`Dispose` 或所属地图卸载）。 |
| `void SetParam(string name, float value)` | 实时修改运行时参数。当前内置三个立即生效的参数名：`intensity`（同时缩放粒子和点光亮度）、`rate`（只缩放 L1 与 L2 的连续发射速率，不缩放 `bursts`；须为有限的非负值，否则抛 `ArgumentOutOfRangeException`；0 只暂停连续发射）、`scale`（乘算根节点缩放）。其他名字会被记录下来但不会影响模拟。 |
| `void SetLightIntensity(float intensity)` | 运行时单独调整本句柄所有视觉点光的强度倍率（最终光强乘算 `intensity` 参数 × 本倍率 × 淡出系数 × `intensityOverTime` 曲线），**不影响粒子、扭曲、Ribbon 或全屏压暗**。须为有限且 `>= 0` 的值（无上限，`0` 时跳过光池绘制），非法值在修改前抛出 `ArgumentOutOfRangeException`。空句柄无操作；已死亡句柄先做入口校验再无操作。 |
| `void SetLightColor(Vector3 colorRgb)` | 运行时单独覆盖本句柄所有视觉点光的基础 RGB 颜色（替代资产中声明的 `PointLightSpec.ColorRgb`），**不影响粒子**。三个分量须全部有限且在 `[0, 1]` 内，非法值在修改前抛出 `ArgumentOutOfRangeException`。空句柄无操作；已死亡句柄先做入口校验再无操作。 |
| `void Stop(bool allowFadeOut = true)` | `true` 时：资产有 `stopState` 则进入它并播完；随后停止新发射、点光在 `0.25s` 内淡出、空中粒子跑完寿命后回收。没有 `stopState` 时立即开始淡出。`false` 时立刻切断所有粒子与点光。重复调用无效果。 |
| `void Dispose()` | 等价于 `Stop(false)`，幂等。在存活地图上的宿主物体销毁或移除时（例如 `Thing.DeSpawn`）请主动调用以释放长生命周期特效；地图卸载时引擎会自动回收（见下文）。 |

所有事件（包括 `InteractionNotify`）都在主线程的每帧推进中按发生顺序派发，所以在回调里调用 `GoTo` 或 `Stop` 不会重入正在派发的播放：调用立即生效（离开的状态的节点在当帧就停止新发射），由它引起的事件在下一帧派发。`Stop(false)` 与 `Dispose` 之后的 `Finished` 在下一帧派发。RimUnity 兼容播放（`External`）没有状态与时间轴事件：`Notify`、`InteractionNotify` 与 `StateChanged` 只来自 RimLumen 原生部分，`Finished` 在两部分都结束后触发。

#### 识别光标来源示例（`InteractionNotify`）

`LumenCursorSource`（`Kind`、`Source`）区分触发交互事件的来源：

- 真实宿主鼠标（包括存在 `CreateMouseForce` 租约时）：`Kind == LumenCursorSourceKind.HostMouse`，`Source == null`。
- 模组自建世界指针（`CreateCursor` 或非宿主鼠标的 `CreateEnvironmentSource`）：`Kind == LumenCursorSourceKind.ModCursor`，`Source` 为对应的 `ILumenEnvironmentSource` 实例，可用于精确识别特定指针句柄；即使该指针在圈内被 `Dispose()` 或移出地图触发 `CursorExit`，依然能正确归属到原指针。
- 爆炸交互事件（`LumenInteractionTrigger.Explosion`）：`Kind == LumenCursorSourceKind.None`，`Source == null`。

```csharp
handle.InteractionNotify += info =>
{
    // 只响应真实宿主鼠标，忽略其他模组用 CreateCursor 创建的自定义指针
    if (info.Cursor.Kind != LumenCursorSourceKind.HostMouse) return;
    if (info.EventName == "cursorEnter")
        mouseForce = RimLumenApi.CreateMouseForce(map, radius: 3f, strength: -6f);
    else if (info.EventName == "cursorExit")
    {
        mouseForce?.Dispose();
        mouseForce = null;
    }
};
```

#### 地图卸载（`Map.Dispose`）生命周期

- **自动立即释放**：当某张地图卸载（`Map.Dispose`）时，RimLumen 会在前缀钩子中自动对该地图上的全部原生特效句柄以及 RimUnity `External` 句柄立即执行 `Dispose()`（等价于 `Stop(allowFadeOut: false)`，**立即释放而不淡出**），同时清理该地图的碰撞网格、遮挡数据、瞬态脉冲、持续力源与光标状态。**其他地图上的特效完全不受影响**，继续正常播放。
- **无需手写卸图钩子**：作者只需要在存活地图上的物体移除/停用逻辑（如 `ThingComp.PostDeSpawn` / `PostDestroy`）中清理长生命周期句柄，不需要专门为了防止卸图泄漏而编写地图销毁监听；即便在多处重复调用 `Dispose()` 也是幂等安全的。
- **卸图释放后再调用句柄的行为**：
  - `IsAlive` 立即变为 `false`，`Finished` 在下一主线程帧触发一次（若此前已订阅）。
  - `Stop(...)`、`Dispose()`、`Trigger(...)` 均为安全无操作。
  - `GoTo(stateName)`：传入已声明状态名时为安全无操作；传入资产未声明的状态名仍按契约抛出 `ArgumentException`（`External` 句柄始终无操作）。
  - `SetParam(...)`、`SetLightIntensity(...)`、`SetLightColor(...)`：公开入口仍先执行参数范围校验（例如 `SetParam("rate", -1f)`、`SetLightIntensity(-1f)` 或 `SetLightColor` 越界仍抛 `ArgumentOutOfRangeException`），合法参数静默无操作且不改写状态。

---

`LumenEmitterTransform` 是只读的 `World` 矩阵与单位世界 `Rotation` 四元数对：旋转来自完整父级旋转链及请求 / Follow 偏航，与缩放无关，不从矩阵推断，也不是 `ShapeRotation`。节点 `LocalRotation` 与 `ShapeRotation` 一样要求有限单位四元数，平方范数误差不超过 `1e-5`；XML 非有限 yaw 被拒绝。GPU 唯一入口为 `CreateInstance(spec, LumenEmitterTransform, mapIndex, realTime, uint emissionSeed)`，`UpdateInstance` 同样接收完整 transform；CPU `AcquireEmitter` 也要求节点种子。内部 emitter / particle / material / vertex 布局分别为 320 / 64 / 128 / 44 字节，不是公开原始 GPU ABI。

### 4. 原生 HDR 混合空间与扩展绘制

`LumenColorBlendSpace : byte` 提供 `Legacy = 0`（默认）和 `Linear = 1`，控制原生 HDR 层的混合，与发射器的 `ColorSpace` 材质计算相互独立。`RimLumenRenderHost.ColorBlendSpace` 是请求设置；只读的 `CurrentFrameColorBlendSpace` 是当前帧锁存值。安装时初始化锁存值，每帧在 `EngineApplication.PrePollEvents`（584）采集，早于输入、`OnUpdate`（715）和 `BeginMainThreadFrame`（730）。Update 中的设置修改从下一帧生效。

主线程 layer 15 或显式 HDR pass 绘制的生产者只能读取当前帧锁存值，不能读取请求设置作为绘制值。贡献者使用 `LumenCaptureContext.ColorBlendSpace`，将其复制进不可变帧数据，并在录制时使用 `LumenHdrDrawContext.ColorBlendSpace`；渲染线程不读取可变设置。内置 L1 / L2 直接进入 HDR pass；当前没有内置 layer 15 生产者，Showcase 原有参考面片保持 layer 0。

外部 GLSL 在宿主注册着色器根目录后可包含 `RimLumen/RimLumenColorSpace.glsl`。其中 `lumenDecodeStored(vec3)` / `lumenEncodeStored(vec3)` 提供 D / E，`lumenColorForBlendSpace(vec4 storedColor, bool linearBlendSpace)` 转换**未预乘**的 Stored RGB，保留 alpha。须先调用辅助函数，再按混合模式预乘；不得解码已经预乘的 RGB：

```glsl
#include "RimLumen/RimLumenColorSpace.glsl"
// storedColor 是材质计算得到的直通 RGBA；linearBlendSpace 来自本帧锁存值。
vec4 layerColor = lumenColorForBlendSpace(storedColor, linearBlendSpace);
if (premultipliedBlend) layerColor.rgb *= layerColor.a;
```

Linear 模式先对直通材质 RGB 解码，再进行 alpha / 硬件混合。原生 HDR 层和 group 0 宿主 Bloom 保持线性辐射（宿主 Bloom prefilter 先解码 Stored 的 glow 拷贝）；合成时在线性光下叠到解码后的场景上，只编码一次：`E(compress(D(scene) × (1 - a) + hdr + bloom))`，其中 `compress` 在峰值不超过 1 时为恒等。`hdr` 与 `bloom` 均为零的像素保持场景不变。AlphaBlend 与 Premultiplied 遵循同一规则，alpha 始终表示覆盖度。例如 `c=0.5, a=0.5` 叠在 `0.5` 灰场景上，两种模式都得 `0.5`；叠在黑色上，Legacy 得 `0.25`，Linear 约为 `0.36078`；这是公式示例，并非实测像素。光影包的 `hdr` 和 `bloom` 跟随 `ubo.ColorBlendSpace`，`glow` 和 `scene` 仍为 Stored，晚组 1～3 不变。自定义光影包在 Linear 模式下须自行完成同样的解码、混合、编码；不再额外分配图像。

### 5. 屏幕扭曲与第三方写入

`RimLumenRenderHost.DistortionPassId` 的绘制在 3152 组累加到 `R16G16SFloat` 的 `distortion` 输入。第三方可在 layer 14 绘制，或提交带该 pass ID 的动态 `MeshDrawCommand`；不支持持久绘制源。RG 是场景采样偏移，单位为帧缓冲像素，+x 向右、+y 向下；要让场景从中心向外移动，写入反向偏移。混合为 `One, One`，无深度附件，每帧清零。没有扭曲绘制时不分配目标或录制扭曲 pass，使用全零占位。

玩家设置“Distortion also refracts RimLumen effects”默认开启。自定义合成可在 UBO 声明之后包含 `PostFx/RimLumenDistortion.glslinc`：`lumenRefractedUv(distortionImage, uv)` 返回场景采样 UV，`lumenLayerUv(uv, sceneUv)` 根据设置选择效果层采样 UV。后者要求使用 `PostFx/RimLumenPackUniforms.glslinc` 的 224 字节 UBO。零偏移或非有限偏移保持原 UV。`PostFx/RimLumenPackComposite.glslinc` 已包含这两个函数，并提供完整的标准合成入口，见第九章第 4 节“标准合成入口”。

### 6. 环境脉冲与持续力源 / 光标源

模组可在主线程通过 `RimLumenApi` 向指定地图注入爆炸冲击波、径向脉冲、跟随真实鼠标的推/吸力租约或自定义世界坐标指针：

```csharp
// 1. 原版预设球壳爆炸波（同时驱动粒子推力与 Explosion 交互事件）
RimLumenApi.EmitExplosion(map, new System.Numerics.Vector3(cell.x + 0.5f, 0f, cell.z + 0.5f), radius: 6f, strengthScale: 1f);

// 2. 自定义环境脉冲（支持 HorizontalRadial / SphericalRadial / SphericalWave）
RimLumenApi.EmitEnvironmentPulse(new LumenEnvironmentPulseRequest
{
    MapIndex = map.uniqueID, // -1 在调用时解析为 Find.CurrentMap.uniqueID
    Channel = LumenEnvironmentChannel.Explosion,
    Shape = LumenEnvironmentForceShape.SphericalRadial,
    CenterWorld = originWorld,
    Radius = 5f,
    Strength = -18f, // 正值向外排斥，负值向内吸引
    Duration = 0.35f,
    RealTime = false,
});

// 3. 跟随宿主鼠标的持续推/吸力租约（用毕 Dispose 立即停用）
using ILumenEnvironmentSource mouseForce = RimLumenApi.CreateMouseForce(map, radius: 5f, strength: 4f);

// 4. 模组自定义世界坐标指针（strength == 0 时仅触发 Cursor* 事件不推粒子；非 0 时同时施加 HorizontalRadial 力）
using ILumenEnvironmentSource aimCursor = RimLumenApi.CreateCursor(map, initialWorldPos, radius: 4f, strength: -6f);
aimCursor.SetPosition(clampedAimWorldPos);
```

- **句柄契约（`ILumenEnvironmentSource`）**：公开 `IsAlive`、`MapIndex`、`SetPosition(Vector3)`、`SetStrength(float)`、`SetRadius(float)` 与 `Dispose()`。`FollowHostMouse == true` 时调用 `SetPosition` 抛 `InvalidOperationException`；`Channel == None`（纯事件指针，`TriggersCursorEvents == true`）时 `Radius` 与 `Strength` 必须保持 `0`。每张地图最多保留 `8` 条瞬态脉冲（超量淘汰最老脉冲）和 `8` 个持续源（超量记录节流警告并返回 `IsAlive == false` 的空句柄）；渲染熔断时脉冲为空操作、创建源返回空句柄。地图销毁（`Map.Dispose`）时立即释放该地图的全部脉冲、持续源与光标状态，不影响其他地图。
- **自定义世界指针（`CreateCursor` / `FollowHostMouse = false`）的屏幕速度换算与非当前地图行为**：
  - 当 `cursor.MapIndex == CurrentMapIndex` 且当前帧视口有效（`ViewportHeight > 0`）时，引擎使用**本帧同一个**相机矩阵 `ViewProjection = ProjectionMatrix × ViewMatrix` 将该指针的「上一帧世界坐标」与「本帧世界坐标」同时投影到屏幕高度坐标系 `((ndcX + 1) × 0.5 × (W / H), (1 - ndcY) × 0.5)`，再按 `Δscreen / dt_real` 与 `tau = 0.05 s` EMA 计算速度（单位 `vh/s`，与宿主鼠标完全同量纲）。由于两端点共用当帧 `ViewProjection`，单纯平移或缩放镜头不会给静止的世界坐标指针引入虚假速度。
  - 当 `cursor.MapIndex != CurrentMapIndex`（该指针位于后台非当前渲染地图）时，其力场与水平位置 `PositionXZ` 在所属地图照常生效（粒子推/吸以及 `minCursorSpeed == 0` 的 `CursorEnter` / `CursorExit` / `CursorStay` 正常触发），屏幕速度记为 `0` 并清空投影历史；切回该地图的首帧从速度 `0` 平滑起步，不产生跨镜头尖峰。

## 七、贴图注册与兼容注意事项

### 1. 自定义粒子贴图（`LumenTextureRegistry`）

发射器填写的 `textureKey` 按以下顺序在主线程解析：

1. 先查 `LumenTextureRegistry.Register(string key, Waylith.Rendering.Texture texture)` 显式注册过的贴图；
2. 未命中时，调用游戏原版 `ContentFinder<UnityEngine.Texture2D>.Get(key, reportFailure: false)` 加载模组 `Textures/` 目录下的图片（例如 `"RimLumen/Effects/Spark"`）；
3. 仍找不到时，退回程序化默认圆斑，并且每个缺失的 `key` 只在日志打印一次警告。未指定 `textureKey` 时也使用程序化圆斑。其 alpha 为 `max(0, 1 - r²)²`，`r` 为片元内的径向坐标；它与序列帧 atlas UV 独立，不随帧变化。

Linear 材质在主线程解析贴图时读取 `Texture2D.CpuData.Linear`：原生 ContentFinder 贴图为 `false`，RimUnity 贴图保留导出标志。无需也不能编写 `textureSrgb` 字段；UNorm、BC-UNorm 和 SFloat 格式不触发 GPU 自动 sRGB 解码。存在的贴图若不是 `Texture2D` 或缺少 `CpuData`，Linear 材质会报错并指出贴图键及缺失的颜色元数据。Stored 材质和公开 `Register` 行为不变；找不到贴图时仍回退到程序化圆斑。

> 不要在多线程或渲染回调里调用贴图注册。

### 2. 原版加法发光自动增强的兼容现状

RimLumen 默认对原版及第三方模组的加法混合绘制（`Blend.Enabled` 且 `DstColor == One`、`ColorOp == Add`、`SrcColor` 为 `SrcAlpha` 或 `One`、且不写深度）额外画一份拷贝进入 HDR 泛光，并内置排除了 5 个全屏/环境遮罩键：`GlowOverlay`、`OxygenOverlayIndoors`、`GravshipLensFlare`、`UnlitAdditive`、`MoteWater`。

原版绘制保持原样，发光核心仍由原版场景画出；拷贝只写入独立的 `glow` 目标，不进入 `hdr` 层，也不参与合成的核心项。早组拷贝供内置 Bloom 预过滤和光影包的 `glow` 输入使用，后续组只供宿主 Bloom 使用。因此发光下方的地面不会被压暗。关闭该开关或触发其熔断后，原版发光不再有任何增强。熔断在本次游戏进程内一直保持，修改设置不会解除，重启游戏后恢复；没有其他原生 HDR 效果、且当前光影包不改写场景时，画面与原版一致。

按有效 `FinalDrawItem.RenderQueue` 分为四组，分别在地图 Pass 内的边界执行：`q < 3152` → 3152、`[3152, 3169)` → 3169、`[3169, 3178)` → 3178、`[3178, int.MaxValue)` → 地图末尾 `int.MaxValue`。各组不合并；边界在同队列的原版场景抓取之前执行。

3152 组在有 HDR 绘制、早组发光拷贝或扭曲绘制，或光影包启用 `runOnEmptyFrames` 时运行一次完整渲染链。直接通过 `RecordHdrDraws` 绘制的贡献者（包括已有实现），必须在该帧捕获后让 `ILumenFrameContributor.RequiresDirectHdrPass` 返回 `true`。默认值为 `false`：路由的绘制按实际数量计入，仅有生命周期更新或计算不会开启 HDR Pass。

该组位于原版 3152 Distortion 抓取之前；包的 `glow` 只含 `q < 3152` 拷贝，`scene` 和 `depth` 是该边界的独立同帧快照，不是后续边界的快照。最终合成写回地图颜色，不采样正在写入的颜色图像。`pack.json` 的 `"backbuffer"` 名称与 PostEffectPass 合成 ABI 不变，名称表示最终合成输出，而不是交换链插槽。

后续组只重画各自的加法发光拷贝，执行宿主 Bloom 预过滤、降采样、升采样，再将 Bloom 的 RGB 加到场景并保留目标 Alpha，不做色调映射。原始核心已经在场景中，不会再次加入；原生 HDR 粒子、调色、雾、自定义 DAG 和历史缓冲也不会重跑。后续组使用同一帧捕获的当前包 `BloomParams`（强度、阈值、knee、scatter）及请求的 mip 级数；组为空或 mip 级数为 0 时，不添加该组边界或 Pass。

自定义 `bloomPrefilterShader`、`bloomDownShader` 和 `bloomUpShader` 只用于 3152 组，后续组使用宿主着色器，并不等价于任意自定义 Bloom。Foggy 的后续 Bloom 不照亮薄雾，也不使用依赖雾的 scatter 增益；Crisp 等包的合成色彩映射不作用于后续 Bloom。光影包 DAG 和历史缓冲只随 3152 组执行一次，不按组重复。

已安装原版及 DLC 的静态清单中，3155 仪式蜡烛在 3169 组增强，位于天气雾 3169 和太阳阴影 3170 之前；3177 轨道 / 电力光束及端点在 3178 组增强，位于战争迷雾 3175 之后、Gravship 抓取及 Darkness 3180 之前；3181 重力场、3185 引擎、3201 推进火焰和 4000 Noctol 眼睛在地图末尾增强。清单中 `[3169, 3174]` 和 `[3178, 3179]` 没有符合条件的绘制。末组 Bloom 晚于 3201 Screen 和 3251 VoidNode 抓取，因此不包含在这两次抓取中；不保证所有覆盖层、抓取或第三方绘制顺序。这些是静态顺序契约，实机表现尚未验证。

如果在自定义 `ShaderDef` 上不想被自动重画增强，可以挂载 `<li Class="RimLumen.Core.Compat.LumenEmissiveModExtension"><EnableHdrBloom>false</EnableHdrBloom></li>` 进行逐 `ShaderDef` 排除。（`HdrMultiplier` 字段已移除，写 `<hdrMultiplier>` 会在 Def 校验时报错；只有 `EnableHdrBloom` 生效。）

### 3. 游戏逻辑光（`CompRimLumenLogicalLight`）

`pointLight` 只照亮画面。建筑需要影响心情、工作速度、植物生长和光照读数时，在 ThingDef 上挂逻辑光组件：

```xml
<comps>
  <li Class="RimLumen.Core.Lighting.CompProperties_RimLumenLogicalLight">
    <glowRadius>6</glowRadius>
  </li>
</comps>
```

- **作用范围**：只抬高 `GlowGrid.GroundGlowAt`，效果等同同半径的白色、无过亮原版 `CompGlower`。不进入原版 `GlowGrid`，`VisualGlowAt`、原版八角形光照层和光影包 `mapLightField` 的 G 通道都保持不变。
- **光照曲线**：按原版八邻域洪泛计算距离，墙体等 `blockLight` 建筑会遮挡，光线可以绕过门洞和墙角。光源附近为 50%（「明亮」），`glowRadius` 外为 0。多个逻辑光重叠时取最大值，再与原版结果（含天光）取最大值；真空地形没有地面光。
- **点亮条件**：与 `CompGlower` 相同。建筑已生成，`FlickUtility.WantsToBeOn` 为真，且建筑及其全部实现 `IThingGlower` 的组件都返回 `ShouldBeLitNow()`。因此电力、开关、燃料和日程表组件无需额外配置，组件也响应同一组信号（`PowerTurnedOn`、`FlickedOff`、`RanOutOfFuel` 等）。
- **生效时机**：与原版光照一致，在每帧 `GlowGridUpdate_First` 重算并触发 `GlowChanged` 事件。光源开关或光照范围内的墙体变化时才重算。
- **校验**：`glowRadius` 必须是有限值，取值范围为 `(0, 40]` 格，越界时 Def 校验报错。组件没有颜色、强度和过亮半径字段。
- **搭配视觉光**：需要可见的光池时，再播放带 `pointLight` 的特效。两者互不影响，不会在画面上叠加原版光照。
- **不要同时挂 `CompGlower`**：原版发光组件会写入 `GlowGrid`，并在画面上画出八角形光照。

启用「娱乐演示建筑」设置后，「娱乐」建造菜单提供三盏对照路灯：`RimLumen_StreetLamp_Visual` 只有视觉光，`RimLumen_StreetLamp_Logic` 只有逻辑光，`RimLumen_StreetLamp_Both` 两者都有。

---

### 4. 光池遮挡与照明接管

#### 光池遮挡图

RimLumen 的视觉光池（`pointLight` 效果光池，以及接管开启时的原版发光体光池）都按一张专用的遮挡图计算视线。遮挡图与粒子碰撞网格无关，每张地图单独维护，只有当前地图持有 GPU 纹理。分辨率为每格 4×4 纹素。

**哪些物体挡光**

判定只看 def 字段，不看名字，所以沿用原版写法的模组建筑自动生效。

| 类别 | 判定 | 对光池的作用 |
| --- | --- | --- |
| 墙、平滑墙、天然岩石、门、冷却器等 | `def.blockLight` | 无限高遮挡，按占据的整格遮挡，不读贴图 |
| 掩体（沙袋、路障、矮墙、部分植物和物品） | 非 `blockLight`，`Fillage == Partial`，类别为建筑、植物或物品，且没有高度（见下一行） | 部分透光，强度由 `fillPercent` 决定 |
| `Fillage == Full` 但非 `blockLight` 的物体 | 同上 | 按 `fillPercent ≈ 1` 的掩体处理，几乎不透光，但不走墙体规则 |
| 有高度的物体（柱子、雕像、家具、植物、石棺等） | 非 `blockLight`，开启日影时有 `staticSunShadowHeight > 0` 的 edifice 建筑，或有 `graphicData.shadowData` 的物体（`RealtimeOnly` 不取 `shadowData`） | 按贴图轮廓投物体阴影，不按 `fillPercent` 部分透光 |

小人、动物、mote 和投射物不进遮挡图。屋顶不挡光，地图外的位置也不挡光。读不到贴图像素的有高度物体按占据的格子实心投影，每个 def 只警告一次；读不到贴图的掩体不参与遮挡。

**墙与门**

- 墙、岩石和门按整格遮挡，链接墙贴图的圆角和缺口不影响光影。
- 灯嵌在墙里时，灯所在的那段实心不挡它自己的光。
- 只有第一层墙格受光：墙格里每一点取它朝光、且外侧不是墙的那条格边外，与它平齐的地面点的亮度，所以墙面随面前的地面连续变化，不会逐格交替明暗。更深的墙格、山体内部，以及只在角上接触房间的岩石都保持黑暗。
- 关闭的门完全挡光。门打开时，光只从门扇让出的缝隙通过：普通门的开口半宽为 `0.45 × 开门量`，多格门为 `0.35 × 开门量`（单位：门宽）。多格门卡在打开状态（`StuckOpen`）时不画门扇，视为完全敞开。
- 门的开合每帧轮询，只更新一张小的门状态纹理，开关门不会触发整张遮挡图重建。

**掩体透射**

掩体按穿过的距离衰减，与步长无关：

```
T = Π (1 − o_i)^(Δs_i)
```

`o_i` 是第 i 段的不透明度（贴图 alpha × `fillPercent`），`Δs_i` 是射线在该段走过的格数。光线正交穿过 1 格宽的沙袋，透射率为 `1 − fillPercent`；斜穿路径更长，遮挡更多。

**物体阴影**

不挡光但有高度的物体按自己的贴图轮廓，沿远离光源的方向投出阴影。效果光池、原版发光体光池和接管开启时的太阳都用同一套规则。

| 条件 | 规则 |
| --- | --- |
| 类别 | 建筑、植物或物品，且不是 `blockLight` |
| 高度 | 地图开启日影且建筑属于 edifice 时，优先取正数 `staticSunShadowHeight`；否则取 `graphicData.shadowData` 的高度（植物乘生长阶段的尺寸，最高 1 格），`RealtimeOnly` 物体不取 `shadowData` |
| 形状 | 贴图 alpha ≥ 0.5 的轮廓，简化误差不超过 1/32 格 |
| 读不到贴图 | 按占据的格子实心投影，每个 def 只警告一次 |

有高度的物体只投阴影，即使它有 `fillPercent` 也不按掩体透光。墙、岩石和门的遮挡规则不变。

**阴影的长度和强度**

光源高 H、物体高 h、水平距离 d 时：

- `h < H`：阴影延伸到物体之后 `d·h/(H − h)` 格。
- `h ≥ H`：阴影一直延伸到光池边缘。
- `h < H` 时，设 t 为从地面点射向光源的光线穿过物体轮廓时的高度。带 `shadowData` 的物体强度为 `1 − t/h`，沿高度淡出；`staticSunShadowHeight` 的建筑强度为 1。
- `h ≥ H` 时，所有物体的阴影都从轮廓处沿地面线性淡出，到光池边缘降为 0，与原版 `SunShadowFade` 沿拉伸四边形淡出的方式相同。光源贴地（H = 0）时也不会出现实心阴影块。

效果光池的 H 取节点世界 Y，原版发光体统一取 H = 1 格。太阳按原版投影向量 `_CastVect` 投影，强度规则与点光源相同。

**叠加规则**

- 每盏灯只压暗自己的光池：该灯的光项乘以 `1 − 阴影强度`，再与其他光池相加。光池之后的合成公式不变。
- 同一盏灯下几个物体的阴影重叠时，取其中最强的一个，只压暗一次。
- 物体自己的贴图不会被自己或别的物体阴影压暗。阴影画在地面高度，贴图像素由场景深度挡住。
- 物体占据的格子包含光源所在格时，它不给这盏灯投影，例如落地灯不挡自己的光。别的灯照常受它遮挡。
- 阴影边缘按轮廓几何逐像素计算，没有半影。
- **单灯 `castShadows` 开关**：特效点光可在资产中声明 `castShadows`（JSON `"castShadows"`、XML `<castShadows>`、C# `PointLightSpec.CastShadows`，默认 `true`，不提供运行时修改 API）。设为 `false` 时，该点光完全跳过遮挡图（不被墙、门、岩石、掩体挡住），也不生成物体阴影几何、不占用阴影遮罩通道，即使全局 `objectShadows` 开启也是如此；设为 `true` 时受墙、门、岩石、掩体遮挡，并在光影包及设置全局 `objectShadows` 开启时投射物体轮廓阴影。原版发光体与接管太阳无 `castShadows` 字段，固定投影，仅受全局 `objectShadows` 控制。

**接管开启时的太阳阴影**

接管地图照明后，物体的日影由物体阴影绘制，形状取贴图轮廓，不用原版的 `shadowData` 盒子。动态阴影仍按 `min(S, s_d)` 合成，`S` 已包含物体日影，同一像素只压暗一次。

**平滑边缘**

只有 `blockLight` 物体写入有符号距离，表示每个纹素到其占据格子边缘的距离。每一步对周围 2×2 纹素的距离做双线性插值，所以影子边缘的位置精确到纹素以下：遮挡从轮廓边开始，在轮廓内 1/8 纹素（约 0.03 格）内从 0 升到完全遮挡。日影和点光源用同一条规则。掩体对周围 2×2 纹素的不透明度做双线性插值，边缘是软的。

**何时更新**

遮挡图靠每张地图的“盖章台账”增量更新。台账记录每个物体上次写入的矩形：

1. 物体生成、消失或贴图变化（材料、植物生长、链接墙邻居变化）时，先清掉它的旧矩形。
2. 台账里与已清区域相交的其他物体全部重写，所以贴图向外伸出好几格的大树也不会留洞或残影。
3. 原版要求连带重绘 8 个邻格时（链接墙），邻格的物体一起重写。

增量结果与整图重建逐字节相同。主纹理只在有变化的帧上传，每帧最多一次。物体轮廓共用这份台账：物体生成、消失或贴图变化时，其所在的 8×8 格区块的阴影网格在下一帧重建；没有变化的帧不重建，也不上传。

#### 照明接管开关

**设置项**

| 项目 | 值 |
| --- | --- |
| 界面文字 | 接管地图照明与日影 |
| 设置字段 | `RimLumenSettings.LightingTakeover` |
| 存档键 | `lightingTakeover` |
| 默认值 | 关闭 |

开关关闭时，画面与没有这个开关时完全一致：光池在原版照明之后合成，原版日影和月影落进光池时按 `(c+L)/(1+L)` 抬升。

**生效条件**

每帧求值一次。以下任一条件成立，本帧按关闭处理：

- 设置未勾选。
- 已启用 IsoRim，且其 3D 视图就绪（`IsoRim.Api.ViewReady` 为真）。退出 3D 视图后的下一帧恢复接管。
- 另一个模组覆盖了原版的 `LightOverlay`、`SunShadow` 或 `SunShadowFade` 中的任一个，包括用预编译 SPIR-V 覆盖。此时本次游戏内接管一直关闭，日志里警告一次，写明被覆盖的程序。接管不会只开一半。

**接管后改变的内容**

- **地图照明**：原版的光照覆盖层（`LightOverlay`）换成 RimLumen 的着色器。天空光、屋顶遮盖和室内变暗沿用原版网格的数据。没有阴影、没有光池时，结果与原版逐分量相同。
- **原版发光体**：灯、火堆等原版 `GlowGrid` 光源各自变成一个光池，受遮挡图约束。衰减沿用原版公式 `lerp(1 − d′/R, 1/d′², 0.4)`，其中 `d′ = 1 + 距离`。
- **效果光池变为加性**：效果光池直接加进照明项，不再是 `scene × (1 + L)`。夜间效果光会明显比关闭时亮，这是有意的变化。
- **太阳阴影**：原版的静态日影（`SunShadow`）和打印进地图网格的物体阴影（持久 `SunShadowFade`）不再绘制，墙、岩石和门的阴影由遮挡图重现，其他有高度物体的阴影由物体阴影绘制。阴影方向、长度和颜色取原版的投影向量和阴影色，所以天气、日食和夜晚月影照常变化。
  - 建筑的阴影高度取 `staticSunShadowHeight`；家具、树等带 `shadowData` 的物体高度取原版盒子的高度，并沿高度渐隐。非 `blockLight` 物体的阴影形状取贴图轮廓，不用原版的 `shadowData` 盒子，所以树冠投出整片树影。
  - 日影画在原版 `SunShadow` 的地面高度，墙、雕像等贴图由场景深度挡住，不被压暗，与原版一致。
  - 室内、天然岩石顶和不渲染的地形不画日影，判定沿用原版的模板位 4。
  - 关闭日影的地图（`disableSunShadows` 或生物群系 `disableShadows`）只去掉建筑的静态日影，`shadowData` 阴影照常保留，与原版一致。

**动态阴影的合成规则**

小人、门扇等实时绘制物体的阴影（动态 `SunShadowFade`）仍由原版绘制，只换片元着色器，模板状态不变。设地面太阳系数为 `S`，原版动态阴影系数为 `s_d`，最终系数为：

```
min(S, s_d)
```

同一像素只压暗一次，两层阴影都是 `c` 时结果仍是 `c`，不是 `c²`。地面没有阴影时结果就是 `s_d`，与原版相同。阴影色逐通道计算，彩色天气的阴影色调保持原版。

**不改变的内容**

- 原版 `GlowGrid` 的数值不变。心情、种植、工作速度、小人寻路等游戏逻辑读到的光照与不装 RimLumen 时相同。
- 原版材质、网格和 `MatBases` 都不修改，切换开关在下一帧生效，没有需要恢复的状态。

#### 兼容性

| 模组 | 情况 |
| --- | --- |
| IsoRim | 3D 视图就绪时自动关闭整段接管，光池按开关关闭时的方式合成，遮挡图照常生效 |
| RimIris | 与接管已知不兼容，不做适配。开关关闭时照常兼容 |
| RimUnity | 粒子、泛光和 ScreenEfx 不受影响；它读取的 `GlowGrid` 数值不变 |

#### 已知差异

- 原版发光体绕墙角按路径距离扩散，接管后的光池按直线视线计算，墙角附近的光形与原版不同。`GlowGrid` 数值不受影响。
- 真空地形上原版 `VisualGlowAt` 为 0，接管后的光池不复刻这一点（Odyssey 太空地图）。
- 射线紧贴着刚离开的墙、擦过另一段墙不足 1/8 纹素（约 0.03 格）时，这段擦边没有软边。真正穿过另一段墙仍然完全遮挡。
- 物体高度跨过光源高度时，阴影会从有限长度突然变成延伸到光池边缘的淡出阴影。
- 光池半径以外不画物体阴影。
- 阴影按贴图在地面上的轮廓投出。直立贴图（如柱子）在相邻格连排时轮廓首尾相连，连成一整条影子，柱子之间不透光。

## 八、可选 RimUnity 桥接说明

当游戏中存在 RimUnity 运行时（独立版 `Chezhou.RimUnity`，或其他模组内嵌的 RimUnity）时，`RimLumen.Adapter.RimUnity` 会读取其导出的 `catalog.json`、预制体 JSON（含 `.json.gz`）和 `.rutex` 贴图，并将粒子节点按功能自动分流：

- **转入原生 HDR / GPU（或 CPU）**：受支持的基础形状及其形状局部位置、旋转、缩放（TRS）、曲线、渐变、贴图、序列帧、周期发射、受概率控制的计划脉冲，以及 `mode = PerParticle` 的粒子 `trails` 模块（配合 `renderer.trailMaterial`，`worldSpace` 按 RimUnity 默认值 `false` 读取，`MaxPoints` 按 `clamp(ceil(maxParticleLifetime * trailLifetime * (sizeAffectsLifetime ? maxSize : 1) * 60) + 2, 16, 256)` 推导，贴图通过 `RimUnityAssetProvider` 注册）。
- **保留在原 RimUnity 播放器混播（`External`）**：节点启用了 `subEmitters`（含子发射器依赖）、`collision`、`trigger`、`renderMode.Mesh` 或未知 `renderMode`、超出原生颜色范围的材质 `_Color`、线性 `velocityOverLifetime`、`rotationOverLifetime`、变化曲线 `forceOverLifetime`、任何启用的 `lights` 模块（含 `ratio = 1`）、`trails` 的不支持选项（如 `trails.mode.Ribbon` / `trails.mode.<n>`、`trails.ratio.domain`、`trails.minVertexDistance.domain`、`trails.lifetime.dualCurve` / `.variable` / `.curve` / `.domain`、`trails.widthOverTrail.dualCurve` / `.variable` / `.weighted` / `.domain`、`trails.colorOverLifetime` 或 `trails.colorOverTrail` 的 `.random` / `.perceptualBlend` / `.domain`、`trails.textureMode.<n>`、`trails.generateLightingData`、`trails.trailMaterial.null` 以及 `trailMaterial` 的 `_Color.domain`），以及动态圆弧 / 半径模式、align、变化速度 / 力 / 旋转曲线、双曲线随机、几何或形状纹理等尚未覆盖的功能。

导入脉冲的计划时间须严格小于系统 `Duration`。`cycleCount=0` 时，每个系统循环都从同一本地相位重新重复，即使间隔不能整除时长。一个发射器所有脉冲定义展开后的发生次数合计最多 4096；超限时整个发射器转 External 并给出原因，不截断。间隔非有限时转 External；重复时，间隔 `<=0` 也转 External。单次脉冲允许有限的非正间隔，但不使用该间隔。无效计划原因是 `emission.bursts.schedule.domain`，总次数超限原因是 `emission.bursts.occurrenceLimit`。曲线分流只检查启用的模块及有效轴；禁用 emission 中保存的曲线不参与判定。启用 `main.startSize3D`、`main.startRotation3D` 或非零 `startRotation` 时转 External，原因分别为 `main.startSize3D`、`main.startRotation3D`、`main.startRotation`；启用的 `rateOverDistance` 双曲线原因是 `emission.rateOverDistance.dualCurve`。未启用的 3D 轴字段不触发拒绝，初始旋转和 3D 尺寸的原生支持仍延期。

适配器将材质 `_Color` 单独映射到 `materialTint`；Linear 材质在没有其他不支持原因时走原生路径。导入的材质颜色超出上述范围时转外部播放，原因包含材质标识和字段：`material[<asset-id>]._Color.domain`；不截断或折入顶点颜色。

受支持的 `TrailRenderer` / `LineRenderer` 转成原生 Ribbon；不支持的选项保留 External 并报告具体原因。转换后的 Ribbon 保持活动直到效果停止；External 的线条停止时立即结束，轨迹可随淡出停止记录并自然消散。适配器通过资产提供者注册 Ribbon 贴图。此生命周期只适用于 RimUnity 导入，不改变原生 Ribbon 的状态机。转换时轨迹容量为 `max(2, ceil(time × 240))`；渐变乘以材质 `_Color`，`hdrIntensity` 为 1。无法转换的情况包括圆角或端帽、TransformZ 对齐、光照数据、不支持的贴图模式或缩放、加权或循环宽度曲线、感知渐变、无效材质、Linear 材质、暂停发射或自动销毁的轨迹、世界空间或闭合线、非两点线、非零起点以及同节点多个 Ribbon。诊断原因按 `trail.` / `line.` 前缀报告，包括 `numCornerVertices`、`numCapVertices`、`alignment.TransformZ`、`generateLightingData`、`textureMode.N`、`textureScale`、`widthMultiplier.domain`、`widthCurve.empty` / `weighted` / `domain` / `wrapMode`、`colorGradient.perceptualBlend`、`sharedMaterials.count`；轨迹还有 `trail.time.domain`、`trail.minVertexDistance.domain`、`trail.emitting`、`trail.autodestruct`，线条还有 `line.useWorldSpace`、`line.loop`、`line.positions.count`、`line.positions.start`，重复组件为 `ribbon.multipleOnNode`。

上层调用 `RimLumenApi.Play` 时无需感知背后走哪一路，同一个 `ILumenEffectHandle` 会同时接管两端生命周期。

---

## 九、可编程光影包开发规范（ShaderPacks）

RimLumen 支持声明式多 Pass 光影包（ShaderPacks）。模组作者或玩家只需放置 `pack.json` 与 GLSL `#version 450` 片段着色器，无需编写 C# 代码即可扩展全屏后处理、替换 Bloom 算法、读取场景深度与地图光场，并在模组设置中暴露实时调节滑杆。

### 1. 目录结构、扫描顺序与覆盖规则

每个光影包是一个独立子目录，至少包含一份 `pack.json` 清单文件：

```text
1.7/ShaderPacks/
  MyShaderPack/
    pack.json
    Composite.frag.glsl
    Common.glslinc
```

#### 扫描根目录与覆盖优先级

`ShaderPackCatalog` 只扫描每个根目录下的**直接子目录**（按目录名不区分大小写排序），并检查其中是否存在 `pack.json`。加载顺序从低到高如下，后加载的包按不区分大小写的 `id` 覆盖先前的同名包（首次出现的 `id` 保留其在列表中的排序位置）：

1. **内置基线**：`StandardEntry`（`id` 为 `"default"`，对应 `ShaderPackSpec.Default`，无磁盘 `pack.json`）。
2. **RimLumen 内置包**：`<RimLumen>/1.7/ShaderPacks/`，随后 `<RimLumen>/ShaderPacks/`（来源标记为 `内置`）。
3. **已启用模组包**：按 `LoadedModManager.RunningMods` 模组加载顺序，依次扫描每个模组的 `<ModRoot>/1.7/ShaderPacks/`，随后 `<ModRoot>/ShaderPacks/`（来源标记为 `模组: <ModName>`）。
4. **玩家本地目录**：`Config/RimLumen/ShaderPacks/`（由游戏 `GenFilePaths.ConfigFolderPath` 解析，来源标记为 `本地`）。本地包优先级最高，适合玩家微调或开发者热重载调试。

> 注意：`"default"` 是内置 `Standard` 基线的保留 ID。任何 `pack.json` 将 `id` 设为 `"default"`（不区分大小写）都会在加载阶段被拒绝并标记错误。

#### 路径安全与发布打包限制

- **相对路径约束**：`pack.json` 中的所有着色器路径（`compositeShader`、`bloomPrefilterShader`、`bloomDownShader`、`bloomUpShader` 与 `passes[].shader`）必须是相对于包目录的路径，禁止绝对路径或 `..` 上级目录穿越。
- **物理路径校验**：加载器会对包根目录与解析后的着色器路径执行 `ResolveLinkTarget`（最多解析 32 跳），拒绝任何指向包目录外部的符号链接或 Windows Junction；包目录自身通过 Junction 挂载（例如开发期的 `Mods/RimLumen`）仍可正常通过校验。
- **发行打包门禁**：`Tools/pack-release.ps1` 会校验 `1.7/ShaderPacks/` 下所有文件扩展名，仅允许 `.json`、`.glsl` 与 `.glslinc`。

---

### 2. `pack.json` 完整结构与字段默认值

`pack.json` 解析器忽略属性名大小写，支持 `//` / `/* */` 注释与尾逗号。

```json
{
  "id": "my_night_glow",
  "name": "My Night Glow",
  "author": "Author",
  "description": "可选说明文本",
  "runOnEmptyFrames": true,
  "requiresSceneDepth": true,
  "requiresMapLightField": true,
  "bloomMipLevels": 5,
  "compositeShader": null,
  "bloomPrefilterShader": null,
  "bloomDownShader": null,
  "bloomUpShader": null,
  "targets": [
    {
      "name": "halfFog",
      "format": "R16G16B16A16SFloat",
      "scale": 0.5,
      "filter": "Linear",
      "persistent": false
    }
  ],
  "passes": [
    {
      "name": "FogPass",
      "shader": "FogPass.frag.glsl",
      "output": "halfFog",
      "blend": "Opaque",
      "extraParams": [1.0, 0.0],
      "inputs": [
        { "binding": 0, "source": "scene" },
        { "binding": 1, "source": "depth" },
        { "binding": 2, "source": "mapLightField" }
      ]
    },
    {
      "name": "Composite",
      "shader": "Composite.frag.glsl",
      "output": "backbuffer",
      "blend": "Opaque",
      "inputs": [
        { "binding": 0, "source": "hdr" },
        { "binding": 1, "source": "bloom" },
        { "binding": 2, "source": "scene" },
        { "binding": 3, "source": "halfFog" }
      ]
    }
  ],
  "options": [
    {
      "key": "fogStrength",
      "label": "夜雾强度 (Fog strength)",
      "target": "packParam0",
      "default": 0.5,
      "min": 0.0,
      "max": 1.0,
      "step": 0.02,
      "tooltip": "调节地面薄雾浓度。"
    }
  ]
}
```

#### 根级字段

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `id` | `string` | 文件夹名 | 包唯一标识（大小写不敏感）；不可为 `"default"`。 |
| `name` | `string` | `id` | 在设置下拉菜单与参数标题栏显示的名称。 |
| `author` | `string` | `"Unknown"` | 作者名称。 |
| `description` | `string` | `""` | 包功能说明，显示在设置摘要区。 |
| `runOnEmptyFrames` | `bool` | `false` | 为 `true` 时，即使当前帧没有任何 HDR 粒子或原版加色重画也强制执行管线；环境压暗、迷雾、全局调色类包应设为 `true`。 |
| `objectShadows` | `bool` | `true` | 有高度的非 `blockLight` 物体为点光源及接管太阳投射轮廓阴影。设置界面“物件投射光源阴影”按光影包保存，存档键为 `objectShadowOverrides`；关闭后墙、岩石和门仍照常遮挡。单盏效果点光若将 `castShadows` 设为 `false`，即使全局 `objectShadows` 开启也同样跳过遮挡与物体阴影；原版发光体与接管太阳无 `castShadows` 字段，固定受全局 `objectShadows` 控制。内置光影包默认开启，Crisp 与 Foggy 均显式声明为 `true`。 |
| `requiresSceneDepth` | `bool` | `false` | 为 `true` 时，空帧也强制将场景深度拷贝到 `depth` 纹理（有 HDR 绘制的帧会自动提供场景深度）。 |
| `requiresMapLightField` | `bool` | `false` | 为 `true` 时，维护并上传当前地图的 `mapLightField` RGBA8 纹理。 |
| `bloomMipLevels` | `int` | `5` | 内置 Bloom 金字塔级数，合法范围 `[0, 7]`；设为 `0` 完全关闭内置 Bloom，四个分组都不运行。原版发光的泛光增强（包括后续组）随之一起关闭；早组发光拷贝仍写入 `glow` 输入，只对自行读取 `glow` 的包可见。 |
| `compositeShader` | `string?` | `null` | 默认合成片段着色器；当 `passes` 为空或最后一个 Pass 未填写 `shader` 时使用，均为空则回退内置 `RimLumenComposite.frag.glsl`。 |
| `bloomPrefilterShader` | `string?` | `null` | 替换内置 Bloom 预过滤着色器（`RimLumenBloomPrefilter.frag.glsl`）。 |
| `bloomDownShader` | `string?` | `null` | 替换内置 Bloom 降采样着色器（`RimLumenBloomDown.frag.glsl`）。 |
| `bloomUpShader` | `string?` | `null` | 替换内置 Bloom 升采样着色器（`RimLumenBloomUp.frag.glsl`）。 |
| `targets` | `Target[]` | `[]` | 自定义离屏渲染目标声明。 |
| `passes` | `Pass[]` | `[]` | 自定义 Render Graph Pass 列表；为空时仅运行内置 Bloom 与合成着色器。 |
| `options` | `Option[]` | `[]` | 模组设置页中的实时滑杆定义。 |

#### `targets[]` 渲染目标字段

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `name` | `string` | 必填 | 目标名称；不可与保留源名重复，不可用 `prev:` 开头，同包内大小写不敏感唯一。 |
| `format` | `string` | `"R16G16B16A16SFloat"` | 可选 `"R16G16B16A16SFloat"`、`"R8G8B8A8UNorm"`、`"R16SFloat"`。 |
| `scale` | `float` | `1.0` | 相对场景目标宽高比例，合法范围 `(0.05, 1.0]`；像素尺寸为 `max(1, round(sceneDim * scale))`。 |
| `filter` | `string` | `"Linear"` | 采样滤波：`"Linear"`（双线性）或 `"Point"`（最近邻）；寻址固定为 `ClampToEdge`。 |
| `persistent` | `bool` | `false` | 为 `true` 时分配长度为 `max(2, FramesInFlight)` 的跨帧环形缓冲（普通目标为 `FramesInFlight`），首帧与重建后自动清零为 `(0, 0, 0, 0)`，允许通过 `prev:<name>` 采样上一渲染帧结果。 |

#### `passes[]` 渲染通道字段

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `name` | `string` | 必填 | Pass 名称（非空）。 |
| `shader` | `string?` | `null` | 片段着色器相对路径。所有离屏 Pass 必填；仅末尾 `backbuffer` Pass 可省略（此时使用 `compositeShader` 或 `RimLumenComposite.frag.glsl`）。 |
| `output` | `string` | 必填 | 输出目标：已声明的 `targets[].name` 或 `"backbuffer"`。 |
| `blend` | `string` | `"Opaque"` | 混合模式：`"Opaque"`、`"PremultipliedAlpha"`（`One / OneMinusSrcAlpha`）或 `"Additive"`（RGB `One / One`，A `Zero / One`）。 |
| `extraParams` | `float[]` | `[0, 0]` | 最多 2 个浮点数，分别传入 `pc.value.z` 与 `pc.value.w`（超过 2 个会报错）。注意：末尾 Pass 省略 `shader` 时不传递 `extraParams`。 |
| `inputs` | `Input[]` | `[]` | 输入绑定 `{ "binding": 0..15 (不含 5), "source": "<name>" }`。 |

#### `options[]` 实时选项字段与滑杆机制

| 字段 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `key` | `string` | 必填 | 选项键（同包内唯一），持久化保存键为 `<packId>:<key>`。 |
| `label` | `string` | `key` | 设置界面的显示名称。 |
| `target` | `string` | 必填 | 绑定的 UBO 槽位（同包内唯一）：`bloomIntensity`、`bloomThreshold`、`bloomKnee`、`bloomScatter`、`packParam0`..`packParam15`。 |
| `default` | `float` | `0.0` | 默认值（加载时自动截断到 `[min, max]`）。 |
| `min` | `float` | `0.0` | 最小值（有限数且 `min <= max`）。 |
| `max` | `float` | `1.0` | 最大值（有限数）。 |
| `step` | `float` | `0.0` | 步进（`>= 0`）；`> 0` 时按 `min + round((val - min) / step) * step` 对齐。 |
| `tooltip` | `string?` | `null` | 悬停提示文本。 |

切换光影包时，`ShaderPackCatalog.ApplyOptionsToRuntime` 先将 4 个 Bloom 参数恢复为基线值（`bloomIntensity = 0.16`、`bloomThreshold = 1.0`、`bloomKnee = 0.5`、`bloomScatter = 0.65`），将 `packParam0..15` 全部清零，再写入本包选项并通过 `ShaderPackRuntimeParams.SetAll` 在锁内一次原子提交。玩家在设置页拖动滑杆时只更新内存中的 UBO 数值，**不会重建 Vulkan 管线或离屏纹理**。

---

### 3. Render Graph 校验规则与运行时隔离

#### 静态 DAG 校验规则（`ShaderPackGraphValidator`）

1. **保留源名**：`hdr`、`glow`、`bloom`、`scene`、`depth`、`mapLightField`、`distortion`、`lightSum`、`backbuffer` 为保留源名，不可作为自定义 `targets[].name`，也不能用 `prev:` 作为自定义目标前缀。
2. **末尾唯一 `backbuffer`**：若 `passes` 非空，仅最后一个 Pass 必须输出到 `"backbuffer"`；其余所有离屏 Pass 必须输出到已声明的 `targets[].name`，且必须使用 `"blend": "Opaque"` 与非空 `shader`。
3. **禁止采样 `backbuffer`**：任何 Pass 的 `inputs[].source` 均不能填 `"backbuffer"`。
4. **无前向引用与无同帧自读**：采样普通 `target` 时，必须有排在当前 Pass 之前的 Pass 已向其写入；禁止在同一 Pass 中既写 `X` 又直接以 `X` 作为输入。
5. **历史目标要求**：仅声明了 `"persistent": true` 的目标 `X` 才允许通过 `"prev:X"` 采样上一帧写入的槽位。
6. **绑定槽位约束**：`inputs[].binding` 必须位于 `[0, 15]`，且不得占用保留 UBO 槽位 `5`，同一 Pass 内不可重复。

默认 Bloom prefilter 对 `hdr` 应用阈值后提取，`glow` 不经阈值、整体并入 Bloom：原版加色发光拷贝画在 8 位场景里，单份不超过 1，经阈值会被全部去掉；其泛光强弱由 `bloomIntensity` 控制。阈值默认 `1.0`（设置与包基线一致），峰值 ≤ 阈值时严格输出 0；`bloomKnee=0` 是硬阈值，无除零。正 knee 在阈值之上按 `excess * smoothstep(0,knee,excess)` 平滑起辉，`excess=max(peak-threshold,0)`。

#### 3152 组空帧 Bloom 跳过规则

即使 `runOnEmptyFrames` 为 `true`，当满足以下任一条件时，运行时仍会跳过内置 Bloom 降采样与升采样链，并将 `bloom` 输入源绑定为 1×1 全黑占位纹理 `black1x1`：

- `bloomMipLevels == 0`；
- 当前帧没有任何 HDR 绘制（含原版发光拷贝，`!hasHdrDraws`），**且**包未设置 `bloomPrefilterShader`、`bloomDownShader`、`bloomUpShader` 中的任意一个路径。

需要基于 `scene` / `depth` / `mapLightField` 在空帧计算自定义 Bloom 散射时，请至少指定一个自定义 Bloom 着色器（如 `bloomPrefilterShader`）并启用 `runOnEmptyFrames: true`。

#### 两级错误隔离

- **扫描与校验期隔离**：`pack.json` 语法错、路径越界、使用保留 ID `"default"` 或图校验不通过时，错误仅保存在该条目的 `LoadError` 中（菜单显示 `[损坏]` 且不可选），不会波及同目录或其它模组的光影包；`FindOrDefault` 会自动回退到内置 `default` 包。若设置中保存的 `selectedShaderPackId` 已不存在（例如已移除的包或损坏条目），启动/应用设置时会记录一条写明原 ID 的 `Log.Warning` 并回落到 `default`，同时丢弃 `objectShadowOverrides` 中找不到对应有效包的旧条目。
- **编译与录制期隔离**：调用热重载或切包时，`RimLumenRenderHost.ReloadShaderPack` 会先用 Slang 预编译所有自定义 `.frag.glsl`；编译失败则保留当前生效包并在 `LastShaderPackError` 记录详情。若非 `default` 包在渲染线程录制阶段抛异常，运行时立即记录 `LastShaderPackError` 并在主线程自动切回 `default` 包，**不会触发全局管线熔断（`FailSafeTripped`）**。

---

### 4. GLSL `#version 450` 着色器契约

#### 内置采样源与占位纹理

| 源名称 | 格式与滤波 | 未激活时的占位纹理 | 说明 |
| --- | --- | --- | --- |
| `hdr` | `R16G16B16A16SFloat` / `Linear` | — | RimLumen 原生 HDR 绘制层：RGB 为预乘颜色；A 为原生 Alpha / 预乘粒子的覆盖度，加法粒子写 0。不含原版发光拷贝。合成后受后续地图覆盖层处理。 |
| `glow` | `R16G16B16A16SFloat` / `Linear` | `black1x1`（全 0） | 原版及第三方加法发光的拷贝，未截断的叠加值。场景里已有这些发光的核心，合成时不要再把它加回场景；用于泛光、光晕、拖尾等。在 3152 边界前捕获，尚未经过后续地图覆盖层。A 未使用。 |
| `bloom` | `R16G16B16A16SFloat` / `Linear` | `black1x1`（`R8G8B8A8UNorm` 全 0） | 内置多级 Bloom 金字塔输出。 |
| `scene` | 场景主色彩格式 / `Linear` | — | 3152 边界处地图、角色与建筑主场景的独立同帧颜色拷贝。 |
| `depth` | `R32SFloat` / `Point` | `depth1x1`（`R32SFloat`，远平面 `0.0`） | 由 3152 边界同帧场景深度拷贝得到、供常规采样的颜色快照。 |
| `mapLightField` | `R8G8B8A8UNorm` / `Linear` | `black1x1`（全 0） | 尺寸为 `mapSizeX x mapSizeZ` 的全图屋顶/人工光/存在使用室外温度的房间/迷雾场。 |
| `distortion` | `R16G16SFloat` / `Linear` | `black1x1`（全 0） | 屏幕尺寸，RG 为场景采样偏移，单位为帧缓冲像素。 |
| `lightSum` | `R16G16B16A16SFloat` / `Linear` | `black1x1`（全 0） | 屏幕尺寸，接管照明帧的逐像素光池总和：原版发光体与 RimLumen 效果光池线性相加，已含遮挡。仅当 `ubo.LayerFlags.y = 1` 时有效，否则为占位纹理。不在任何默认绑定中，需在 `inputs` 显式声明。 |

`hdr`、`glow` 与 `scene` 的 RGB 使用同一种编码，可以直接相加，不需要做 gamma / 线性转换：场景目标是 `B8G8R8A8UNorm`，原版直接按存储值混合，RimLumen 的 HDR 目标用同样的着色器输出与混合方式，只是不截断。`1.0` 等于原版的满亮度，大于 `1.0` 的部分就是原版会截掉的额外亮度。

#### 默认输入绑定（未使用 `passes` 自定义绑定时）

- **默认合成阶段**（`passes` 为空，或末尾 Pass 省略 `shader` 且 `inputs` 为空；`passes` 为空时固定使用 `PremultipliedAlpha` 混合）：
  - `binding = 0`：`hdr`
  - `binding = 1`：`bloom`
  - `binding = 2`：`scene`
  - `binding = 3`：`depth`
  - `binding = 4`：`mapLightField`
  - `binding = 6`：`distortion`
- **自定义 `bloomPrefilterShader`**：
  - `binding = 0`：`hdr`、`binding = 1`：`glow`、`binding = 2`：`scene`、`binding = 3`：`depth`、`binding = 4`：`mapLightField`。
- **自定义 `bloomDownShader`**：
  - `binding = 0`：上一级降采样纹理、`binding = 4`：`mapLightField`。
- **自定义 `bloomUpShader`**：
  - `binding = 0`：更低分辨率升采样输入、`binding = 1`：同级降采样纹理、`binding = 4`：`mapLightField`。

> 混合与 Alpha 提示：`passes` 为空时默认合成 Pass 固定使用 `PremultipliedAlpha` 混合到 3152 边界的地图颜色。若你的合成着色器直接输出最终全屏图像（如含调色、雾效），请输出 `vec4(finalRgb, 1.0)` 或使用显式 `passes` 并设 `"blend": "Opaque"`；若只想把 HDR 粒子与 Bloom 叠加到场景之上，则输出 `vec4(mappedHdr, hdr.a)`：结果为 `mappedHdr + scene * (1 - hdr.a)`，`hdr` 与泛光都为空的像素保持场景原样。色调曲线由各包的合成着色器自行决定；内置默认合成在峰值不超过 1 时原样输出，超过 1 时峰值保持 1，超出部分沿原色相向白色压缩。

> 数值安全提示：`hdr` 是 `RGBA16F`，大量加色粒子叠加后可能溢出成 `Inf`，个别驱动上还可能出现 `NaN`，而不同驱动对它们的处理不一致。凡是直接读取 `hdr` 的 Pass（自定义 prefilter、合成、亮度统计），尤其是写入 `persistent` 历史目标的 Pass，都应先把 `NaN`/`Inf` 置 0 并设上限，否则一个坏像素会被模糊扩散，或长期留在历史缓冲里。可直接调用 `PostFx/RimLumenPackComposite.glslinc` 的 `lumenSanitizeHdr`。

#### 固定顶点接口与 `#include`

全屏三角形由引擎提供，片段着色器只需声明：

```glsl
#version 450
layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;
```

同一光影包内可使用相对路径 `#include "Common.glslinc"` 复用公共函数与 UBO 声明。

#### 标准合成入口

`PostFx/RimLumenPackComposite.glslinc` 汇集内置合成共用的约定：清理 `hdr`、按扭曲采样场景并按玩家设置折射效果层、按混合空间只编码一次、按覆盖度压暗场景。宿主注册着色器根目录后，写 `#include "PostFx/RimLumenPackComposite.glslinc"` 即可使用。

它已包含 `RimLumen/RimLumenColorSpace.glsl`、`PostFx/RimLumenPackUniforms.glslinc` 和 `PostFx/RimLumenDistortion.glslinc`，因此声明了 224 字节的 `ubo`。包含它的包不得再声明自己的 UBO。sampler 由包自己声明，绑定号不受限制。不包含它的已有包不受影响。

| 函数 | 作用 |
| --- | --- |
| `LumenLayerSample lumenSampleLayer(hdrImage, bloomImage, distortionImage, uv, bloomScale)` | 计算 `sceneUv = lumenRefractedUv(...)` 和 `layerUv = lumenLayerUv(...)`，在 `layerUv` 处采样 `hdr` 和 `bloom × bloomScale`。返回结构的字段为 `uv`、`sceneUv`、`layerUv`、`hdr`（RGB 已经过 `lumenSanitizeHdr`，A 为原始覆盖度）和 `bloom`。 |
| `vec3 lumenSanitizeHdr(vec3 c)` | `NaN`/`Inf` 置 0，其余钳制到 `[0, 1024]`。 |
| `vec3 lumenCompressHighlights(vec3 color)` | 内置默认合成的高光压缩：峰值不超过 1 时原样输出，超过 1 时沿原色相向白色压缩。 |
| `bool lumenLayerIsEmpty(LumenLayerSample s)` | `hdr` 与 `bloom` 全为 0。 |
| `vec3 lumenOverScene(sceneStored, layer, coverage, linearBlendSpace)` | 把效果层叠到 Stored 场景上，覆盖度原样使用，由调用方决定是否钳制。Legacy 为 `layer + scene × (1 - coverage)`；Linear 为 `E(max(D(scene) × (1 - coverage) + layer, 0))`，只编码一次。适合 `Opaque` 合成。 |
| `vec4 lumenCompositeOver(LumenLayerSample s, sampler2D sceneImage, vec3 layer)` | `PremultipliedAlpha` 合成的标准输出，`layer` 是包色调映射后的效果层。Legacy 未折射像素返回 `(layer, hdr.a)`，交给硬件混合；Linear 未折射的空像素返回 `vec4(0)`，场景逐位不变；其余像素以钳制到 `[0, 1]` 的覆盖度，不透明地写到折射后的场景上。 |
| `vec4 lumenCompositeDefault(LumenLayerSample s, sampler2D sceneImage)` | 内置默认合成的完整算法。 |

内置默认合成、Crisp 和 Foggy 都基于它实现：默认合成调用 `lumenCompositeDefault`，Crisp 调用 `lumenCompositeOver`，Foggy 调用 `lumenOverScene`。

#### Uniform Buffer（`set = 0, binding = 5`，224 字节 `std140`）

```glsl
layout(std140, set = 0, binding = 5) uniform ShaderPackUniforms
{
    mat4 InvViewProjection; // 偏移   0 (64 B): ViewProjection 逆矩阵（Row-Major 存储）
    vec4 ScreenAndMapSize;  // 偏移  64 (16 B): (1.0/sceneW, 1.0/sceneH, mapSizeX, mapSizeZ)
    float GameSeconds;      // 80: TicksGame / 60
    float RealSeconds;      // 84: host elapsed seconds
    float SkyGlow;          // 88
    float ZoomRootSize;     // 92
    float HasHdrDraws;      // 96
    float HasSceneDepth;    // 100
    float HasMapLightField; // 104
    float IsPaused;         // 108
    float DepthValid;       // 112
    float GameDeltaSeconds; // 116: TicksThisFrame / 60; skipped update => 0
    float RealDeltaSeconds; // 120: host frame delta
    float ColorBlendSpace;  // 124: 0 Legacy（hdr/bloom 为 stored 值），1 Linear（线性辐射）
    vec4 BloomParams;       // 128: intensity, threshold, knee, scatter
    vec4 PackParams[4];     // 144: 4 行，每行 16 字节，共 64 字节
    vec4 LayerFlags;        // 208: x 为效果层折射开关，y 为 lightSum 有效标志，zw 保留为 0
} ubo;
```

- **参数映射**：`options[].target` 的 `packParamN`（`N = 0..15`）对应 `ubo.PackParams[N / 4][N % 4]`；已有着色器需将旧向量成员改为 `PackParams` 数组。
- **当前 ABI**：布局共 224 字节；只声明前 208 字节的包仍有效，但其效果层不折射。`HasHdrDraws`（含早组 glow 拷贝）、`HasSceneDepth`、`HasMapLightField`、`IsPaused` 均为独立的 0/1 float。`DepthValid=1` 表示该边界的真实深度快照，`0` 表示远平面占位，不表示每个像素都有几何体。
- **`LayerFlags.y`**：开启“RimLumen 接管照明”且本帧生效时为 `1`，`lightSum` 绑定的是本帧光池总和；否则为 `0`，绑定的是全黑占位，原版八边形光照覆盖层照常绘制。读 `lightSum` 的包应在 `y = 0` 时回退到 `mapLightField.G`。不声明 `lightSum` 的包不受影响，UBO 大小和已有偏移不变。
- `GameSeconds` 为游戏 ticks / 60，暂停停止；`RealSeconds` 为宿主经过的真实秒数。对应 Delta 字段是本帧步长。

#### Push Constant（16 字节 `vec4`）

```glsl
layout(push_constant) uniform Params { vec4 value; } pc;
```

| 所在 Pass | `pc.value.x` | `pc.value.y` | `pc.value.z` | `pc.value.w` |
| --- | --- | --- | --- | --- |
| 自定义 Pass（含带 `shader` 的末尾 Pass） | `1.0 / outputWidth` | `1.0 / outputHeight` | `extraParams[0]` | `extraParams[1]` |
| 默认合成 Pass（`passes` 为空或末尾无 `shader`） | `bloomIntensity` | `0.0` | `1.0 / sceneWidth` | `1.0 / sceneHeight` |
| `bloomPrefilter` / `bloomDown` | `1.0 / inputWidth` | `1.0 / inputHeight` | `bloomThreshold` | `bloomKnee` |
| `bloomUp` | `1.0 / lowMipWidth` | `1.0 / lowMipHeight` | `bloomScatter` | `0.0` |

#### Reverse-Z 深度与地面坐标反投影

Waylith 采用 Reverse-Z 深度：近平面为 `1.0`，空背景/远平面为 `0.0`；深度未激活时的 `depth1x1` 占位纹理值为 `0.0`，且 `DepthValid=0`。区分真实 3D 几何体（例如 IsoRim 墙体）与平铺地面/天空背景可使用：

```glsl
float depth = texture(depthImage, uv).r;
float is3DGeom = ubo.DepthValid * step(0.0001, min(depth, 1.0 - depth));
```

原版俯视下它同样为 1：原版 `Cutout`、`CutoutPlant`、`CutoutComplex` 着色器写深度（`Data/Core/Defs/ShaderDefs/Shaders.Map.xml`），墙、岩石、植物和物品的精灵像素都会命中，只有地形不写深度。

使用 `ubo.InvViewProjection` 从屏幕 `uv` 重建世界地面（`y = 0`）坐标与地图光场 UV（同时兼容原版俯视与 IsoRim 倾斜视角）：

```glsl
vec2 ndc = uv * 2.0 - 1.0;
vec4 nearW = ubo.InvViewProjection * vec4(ndc, 0.0, 1.0);
vec4 farW  = ubo.InvViewProjection * vec4(ndc, 1.0, 1.0);
vec3 nearP = nearW.xyz / nearW.w;
vec3 farP  = farW.xyz / farW.w;
float span = farP.y - nearP.y;
float t = clamp(-nearP.y / (abs(span) < 1e-6 ? 1e-6 : span), 0.0, 1.0);
vec3 world = mix(nearP, farP, t);
vec2 fieldUv = world.xz / max(ubo.ScreenAndMapSize.zw, vec2(1.0));
bool insideMap = fieldUv.x >= 0.0 && fieldUv.x <= 1.0 && fieldUv.y >= 0.0 && fieldUv.y <= 1.0;
```

#### `mapLightField` 四通道编码规范

`mapLightField` 在地图加载与区域网格重建（`SectionLayer` 增量更新）时按需同步到 GPU，每像素对应一个地图格，归一化 `[0.0, 1.0]` 通道语义如下：

| 通道 | 含义 | 编码规则（`MapLightFieldEncoder`） |
| --- | --- | --- |
| `R` | 屋顶（`Roofed`） | `RoofGrid.Roofed` 为 true 时 `1.0`（255），否则 0。来源：`Assembly-CSharp.decompiled.cs:92166–92168`。 |
| `G` | 人工地表光（`ArtificialGroundGlow`） | `min(0.5,(max(r,g,b)/255.0)*3.6)`，按 UNorm8 四舍五入，不含天空光。来源：`GlowGrid.GroundGlowAt` 人工光分量，`Assembly-CSharp.decompiled.cs:69541–69542`。半亮度量化为 128/255。 |
| `B` | 存在使用室外温度的房间（`HasOutdoorTemperatureRoom`） | 该格存在 Room 且 `Room.UsesOutdoorTemperature` 为 true 时 `1.0`（255），否则 0；否则明确包含室内温度 Room，以及墙/岩石等无 Room 格。来源：`Assembly-CSharp.decompiled.cs:90349–90358`。这是定义的事实，不是占位或无 Room 格的室内/室外分类；原版 `TryGetDirectAirTemperatureForCell` 无 Room 时返回 false/21f（`:92707–92714`），未给出该 bool 分类。本输入不推断邻格。 |
| `A` | 战争迷雾（`Fogged`） | `FogGrid.IsFogged` 为 true 时 `1.0`（255），否则 0。来源：`Assembly-CSharp.decompiled.cs:68695–68701`。 |

#### 内置光影包参考

| 包 ID | Pass / 目标数 | `runOnEmptyFrames` | `requiresSceneDepth` | `requiresMapLightField` | `bloomMipLevels` | 典型技术参考文件 |
| --- | --- | --- | --- | --- | --- | --- |
| `default` | 内置合成 / 0 | `false` | `false` | `false` | `5` | `1.7/Shaders/PostFx/RimLumenComposite.frag.glsl` |
| `crisp` | 单自定义合成 / 0 | `false` | `false` | `false` | `3` | `1.7/ShaderPacks/Crisp/` |
| `foggy` | 3 Pass / 2 目标 | `true` | `false` | `true` | `7` | `1.7/ShaderPacks/Foggy/` |

`foggy` 的 `FogAndMask` 在 binding 4 读取 `lightSum`。`LayerFlags.y = 1` 时用其亮度（Rec.709 系数）经 `min(0.5, 3.6 × 亮度)` 代替 `mapLightField.G`，作为火光保护与暖雾强度；否则仍用 G。它不读场景深度：IsoRim 3D 视图下，墙面上的雾不再减弱。

---

### 5. 最小可运行光影包示例

将以下两个文件放入 `Config/RimLumen/ShaderPacks/WarmNight/`（或模组的 `1.7/ShaderPacks/WarmNight/`），即可在游戏内设置页切换并热重载。

`pack.json`：

```json
{
  "id": "warm_night",
  "name": "Warm Night (示例夜暗)",
  "author": "YourName",
  "description": "保留室内与火把附近亮度，仅在夜晚压暗未照明野外，并叠加 HDR 与 Bloom。",
  "runOnEmptyFrames": true,
  "requiresSceneDepth": false,
  "requiresMapLightField": true,
  "bloomMipLevels": 5,
  "passes": [
    {
      "name": "Composite",
      "shader": "Composite.frag.glsl",
      "output": "backbuffer",
      "blend": "Opaque",
      "inputs": [
        { "binding": 0, "source": "hdr" },
        { "binding": 1, "source": "bloom" },
        { "binding": 2, "source": "scene" },
        { "binding": 3, "source": "mapLightField" },
        { "binding": 6, "source": "distortion" }
      ]
    }
  ],
  "options": [
    {
      "key": "nightDarkness",
      "label": "野外夜暗强度 (Night darkness)",
      "target": "packParam0",
      "default": 0.45,
      "min": 0.0,
      "max": 0.85,
      "step": 0.05
    }
  ]
}
```

`Composite.frag.glsl`：

```glsl
#version 450
// 声明 224 字节 ubo，并提供标准合成函数。
#include "PostFx/RimLumenPackComposite.glslinc"

layout(set = 0, binding = 0) uniform sampler2D hdrImage;
layout(set = 0, binding = 1) uniform sampler2D bloomImage;
layout(set = 0, binding = 2) uniform sampler2D sceneImage;
layout(set = 0, binding = 3) uniform sampler2D mapLightField;
layout(set = 0, binding = 6) uniform sampler2D distortionImage;
layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

vec3 unproject(vec2 ndc, float z)
{
    vec4 p = ubo.InvViewProjection * vec4(ndc, z, 1.0);
    return p.xyz / p.w;
}

void main()
{
    // hdr 已清理 NaN/Inf；场景按扭曲采样，效果层按玩家设置折射。
    LumenLayerSample s = lumenSampleLayer(hdrImage, bloomImage, distortionImage, uv, ubo.BloomParams.x);
    vec3 scene = texture(sceneImage, s.sceneUv).rgb;

    vec2 ndc = uv * 2.0 - 1.0;
    vec3 nearP = unproject(ndc, 0.0);
    vec3 farP = unproject(ndc, 1.0);
    float span = farP.y - nearP.y;
    float t = clamp(-nearP.y / (abs(span) < 1e-6 ? 1e-6 : span), 0.0, 1.0);
    vec3 world = mix(nearP, farP, t);

    vec2 fieldUv = world.xz / max(ubo.ScreenAndMapSize.zw, vec2(1.0));
    bool insideMap = fieldUv.x >= 0.0 && fieldUv.x <= 1.0 && fieldUv.y >= 0.0 && fieldUv.y <= 1.0;

    float darkness = 0.0;
    if (ubo.HasMapLightField > 0.5 && insideMap)
    {
        vec4 field = texture(mapLightField, fieldUv);
        float enclosure = field.r * mix(1.0, 0.55, field.b);
        float outdoor = 1.0 - smoothstep(0.25, 0.90, enclosure);
        float litProtect = smoothstep(0.04, 0.45, field.g);
        float night = smoothstep(0.88, 0.22, clamp(ubo.SkyGlow, 0.0, 1.0));
        darkness = night * outdoor * (1.0 - litProtect) * (1.0 - field.a) * clamp(ubo.PackParams[0].x, 0.0, 0.9);
    }

    vec3 base = scene * mix(vec3(1.0), vec3(0.76, 0.86, 1.06), darkness) * (1.0 - darkness * 0.65);
    vec3 hdrAccum = s.hdr.rgb + s.bloom;
    float peak = max(hdrAccum.r, max(hdrAccum.g, hdrAccum.b));
    float shoulder = max(peak - 1.0, 0.0);
    float desat = shoulder / (shoulder + 4.0);
    vec3 hue = hdrAccum / max(peak, 0.00001);
    vec3 mappedHdr = mix(hue, vec3(1.0), desat) * (1.0 - exp(-peak));

    // Legacy 或无效果的像素：按 Stored 值写出压暗后的场景。
    // Linear：在线性光下把效果层叠到解码后的场景上，只编码一次。
    bool linear = ubo.ColorBlendSpace > 0.5 && !lumenLayerIsEmpty(s);
    outColor = vec4(lumenOverScene(base, mappedHdr, clamp(s.hdr.a, 0.0, 1.0), linear), 1.0);
}
```

## 十、框架与适配器扩展 SPI

本章面向实现资产适配器或自定义后端的开发者；内容模组使用 `.lumen.json`、XML 或 `RimLumenApi` 无需实现这些接口。前九章为内容、播放与 ShaderPack 接口。本章类型位于 `RimLumen.Core.Contracts`。

### 1. 注册与资产解析

`LumenHostRegistry` 注册服务、贡献者、GPU 引擎、节点后端和资产提供者。`RegisterContributor` 和 `RegisterAssetProvider` 对同一实例重复注册无效果；贡献者有 `UnregisterContributor`，快照供管线使用。`RegisterGpuParticleEngine` 同时注册贡献者；`RegisterVfxService` 和 GPU 引擎注册会替换对应属性；替换 GPU 引擎不会自动注销原贡献者，调用方应自行注销。节点后端每种 feature 只能有一个不同实例，冲突抛 `InvalidOperationException`；注销只影响后续播放，已有句柄继续持有后端。

主线程启动时调用 `byte LumenHostRegistry.RegisterDrawAdapter(string passName, ILumenDrawAdapter adapter)`。补丁安装成功后再注册。返回的私有 pass 不占用 Unity 图层，与适配器一样在进程内有效。只在 `RimLumenRenderHost.CanRouteAdapterDrawsNow` 和 `RimLumenRenderHost.IsMapMainLayer(layer)` 都为真时，用这个 pass 提交绘制。

每次主线程地图捕获时，宿主按位或合并各适配器的 `int ExcludedGlowLayerMask`，排除对应图层的原版发光拷贝。宿主在每个私有 pass 内按由远到近排序，再调用 `MaterialBinding? AdaptBinding(FinalDrawItem source, LumenColorBlendSpace blendSpace)`。`source` 仅在调用期间借用。返回 `null` 时，宿主按原图层还原绘制；否则，宿主复制到 HDR pass 并管理绘制对象池。返回的 binding 不得写深度，且须在所有在途帧内保持不可变。宿主原样复制源网格、uniform 和资源，因此顶点输入和材质布局必须兼容。不能接管时返回 `null`；抛出异常会触发宿主的渲染故障保护。

`ILumenAssetProvider.TryResolveEffect` 按 ID 提供 `EffectAsset`。提供者按注册逆序查询，命中资产在解析时校验；无效资产被拒绝并记录错误，不继续尝试其他提供者。已解析资产及其嵌套数组视为不可变；热重载返回新实例。Core 的 `InMemoryAssetCatalog` 与 `RimUnityAssetProvider` 是实现；Core 的播放路径在主线程解析提供者。

`ILumenVfxService` 公开 `Capabilities` 和主线程 `Play`：找到资产返回活动句柄，未找到返回无效的已结束句柄。Core 的 `LumenVfxService` 在资产被拒绝或粒子池耗尽时也返回已结束句柄，并记录相应错误或警告。它提供原生播放；适配器的 `RimUnityHybridVfxService` 包装它并处理外部部分。`LumenSceneBootstrap.EnsureInitialized()` 幂等注册 Core 目录、服务及贡献者，服务先于模拟器。

### 2. 帧贡献者与四个上下文

`ILumenFrameContributor` 按帧依序调用：主线程 `CaptureMainThread(LumenCaptureContext)` 捕获不可变输入，主线程 `EnqueuePreCompute(LumenComputeContext)` 提交计算，再由渲染线程 `RecordBufferBarriers(LumenBarrierContext)` 在 HDR pass 前记录屏障，最后在 HDR pass 内调用 `RecordHdrDraws(LumenHdrDrawContext)`。空闲的 `HasActiveWork` 允许跳过工作；`RequiresDirectHdrPass` 在捕获后由主线程读取，默认 false，需要直接绘制时返回 true；路由网格绘制单独计数。

以 `FrameIndex` 关联捕获和录制，录制可能滞后或帧被丢弃；`SubmissionFrameIndex` 只是循环资源槽。上下文不是 GPU 二进制布局。渲染线程借用的帧、纹理只在回调内有效，不可保留或释放，也不可读取游戏主线程 API。捕获上下文提供地图 ID、时间、相机矩阵、视口与本帧地图渲染锁存值 `RendersMap`（对象构造初值为 `true`，`default` 零值为 `false`；世界图层、无标准窗口的长事件或生成地图期间为 `false`，此时管线仍对活动贡献者调用 `CaptureMainThread` 推进状态与时钟，但不调用 `EnqueuePreCompute` 与后续录制回调，第三方贡献者在 `false` 时应只推进状态而不提交绘制或做 GPU 暂存）；计算上下文提供帧与时钟；屏障上下文提供帧命令缓冲；绘制上下文提供 HDR 目标、可空深度和相机数据。Core 服务、CPU 模拟器、GPU 引擎及扭曲和 Ribbon 后端均注册贡献者；适配器的外部播放器也使用贡献者。管线回调异常会触发渲染熔断并记录错误。

主线程 `CaptureMainThread` 期间，自定义粒子后端或适配器可通过 `LumenHostRegistry.GetEnvironmentForces(int mapIndex, LumenEnvironmentChannel channels)` 与 `LumenHostRegistry.GetCursors(int mapIndex)` 只读读取本帧已冻结的世界空间环境力切片 `ReadOnlySpan<LumenEnvironmentForce>`（含 `Channel`、`Shape`、`CenterWorld`、`Radius`、`Strength`、`WaveRadius`、`ShellHalfThickness`）与活动光标快照 `ReadOnlySpan<LumenCursorSnapshot>`（含地面 `PositionXZ`、屏幕高度速度向量 `ScreenVelocity`、标量 `Speed` 与来源 `Source`）；无活动源或光标时返回空切片。

L1 的 `CpuParticleSimulator` 在 Waylith 工作线程上模拟。每帧捕获先完成上一帧的模拟作业并暂存其结果，再在主线程收集本帧全部宿主状态，然后调度下一次模拟，因此 L1 画面固定晚一帧。作业异常在下一次完成时重新抛出，走管线的渲染熔断，不回退到同步模拟。管线摘除或关闭时也会完成在跑的作业，此时 RimLumen 只用 `Log.Error` 记录一次异常，不重新抛出，其余清理照常执行。Waylith 作业运行时在作业出错时也会自行记一条日志。

`AcquireEmitter`、`SetEmitterTransform`、`SetEmitterParams`、`EmitBurst`、`RestartEmitter` 和 `ReleaseEmitter` 都是主线程命令，在下一次捕获时按调用顺序应用。`AcquireEmitter` 当即返回 ID；`EmitBurst` 按调用时的粒子密度稀释。`LiveParticleCount`、`GetLiveParticleCount` 和内部的发射器存活查询读取最近一次完成的模拟。`LiveParticles` 直接读模拟状态，作业进行中读取会抛出 `InvalidOperationException`。游戏内只要 L1 有工作，两次捕获之间都有作业在跑，所以它只适合 WebSim 和离线测试这类调用 `CaptureMainThread` 的宿主。`ReleaseEmitter(id, immediate: true)` 当即让该 ID 失效，应用它的那一帧不再绘制该发射器的粒子和拖尾。对已失效 ID 的调用被忽略。WebSim 和离线测试调用 `CaptureMainThread`，同步执行同一份模拟。

### 3. GPU 粒子与节点后端

`ILumenGpuParticleEngine` 继承帧贡献者，`RegisterGpuParticleEngine` 注册。实例方法在主线程：`CreateInstance` 后以节点索引数组调用 `BindNodeInstances`，再随帧 `UpdateInstance`；`RestartInstance` 重置计划，`EmitBurst` 提交额外粒子，`DestroyInstance` 支持立即释放或等待消散，`IsInstanceAlive` 查询回收状态。`SetInstanceDisplayState(id, isVertical3D, depthReferenceZ)` 在创建时调用，节点声明 `depthMask` 时每帧调用，传入该实例是否按 `Vertical3D` 投影及本帧遮罩参考 Z（无遮罩为 null）；`SetInstanceFrameDelta(id, frameDelta)` 在状态于帧内切换、节点中途重启时调用，下一次捕获只按这段剩余时间推进发射计划一次。ID 属于后端；容量为共享粒子槽数。Core 的 `LumenGpuParticleEngine` 是实现。

`ILumenNodeFeatureBackend` 管理 `LumenNodeFeatureFrame`：其中包含节点世界变换、目标、地图 ID、强度、活动状态、帧时间和 `DepthReferenceZ`。节点声明 `depthMask` 时，`DepthReferenceZ` 是当前帧遮罩参考线的世界 Z（`LumenPlayRequest.DepthReferenceZ` 随 `Follow` 移动后的值）；否则为 null。该帧没有播放原点字段，后端从 `Transform` 读取节点位置。所有实例调用在主线程。`CreateInstance` 在播放时创建非活动实例；进入状态或 Trigger 调用 `RestartInstance`，每帧 `UpdateInstance`，退出状态立即更新为 inactive。淡出停止调用 `DestroyInstance(id, false)` 并等待 `IsInstanceAlive` 为 false；立即停止或释放使用 true。缺少所需后端时播放抛 `InvalidOperationException`。Core 提供扭曲、Ribbon 和全屏压暗后端；兼作帧贡献者的后端先初始化场景，再注册贡献者，确保节点更新先于捕获。

`LumenNodeFeature` 是封闭枚举，只有 `Distortion`、`Ribbon` 和 `ScreenDim`；当前不能通过它添加新的节点种类。

### 4. 适配器示例

`Source/RimLumen.Adapter.RimUnity` 在目标模组存在时扫描包根目录，创建并注册 `RimUnityAssetProvider`，再注册包装原生服务的 `RimUnityHybridVfxService`。提供者按需转换 prefab，并通过贴图桥注册粒子和 Ribbon 纹理；再次 `RegisterPackageRoot` 会清空目录及转换缓存。无法原生转换的组件由外部播放器处理。此分工可作为第三方资产适配器的参考。
