# OpenKSP

**在 Android ARM64 上用 Unity Mono 原生运行《坎巴拉太空计划》。**

OpenKSP 使用你自己的 Kerbal Space Program（KSP）安装目录构建 Android 版。无需手动修改任何原版游戏文件。构建过程只读取原安装目录，APK 和游戏数据包写入项目下的 `out/`。游戏启动后，由 KSP 自己的加载器从 `GameData` 发现资源和托管 DLL 模组。

仓库提供 OpenKSP 源码和构建工具。请自行准备有权使用的 KSP 副本及 Unity 编辑器。

## Mono 怎样在 ARM64 上运行游戏

| 运行层 | 职责 |
| --- | --- |
| Unity Android Player | 在 ARM64 设备上运行引擎，加载场景，负责渲染和物理模拟。 |
| [OpenKSP 原生桥接库](android/bridge/) | 以 `libil2cpp.so` 为库名，导出 Unity Player 所需的 `il2cpp_*` 接口，将程序集查找、对象创建、方法调用等请求交给 Mono。 |
| [Unity Mono](tools/interop/build_arm64.sh) | 在应用进程内启动 Mono 域，从 `KSP_Data/Managed` 加载程序集。JIT 在运行时将托管 IL 编译为 ARM64 机器码，BDWGC 负责垃圾回收。 |

Unity 导出阶段使用 IL2CPP 后端生成 Android Player 工程。[桥接库构建脚本](android/bridge/build.py) 从这份导出中核对 Player 所需的 222 个接口。最终 APK 使用 OpenKSP 编译的桥接库和 ARM64 Mono 运行库。手机直接执行 ARM64 代码，无需模拟桌面 CPU。

游戏的托管程序集和 `GameData` 位于应用的外部文件目录。每次启动时，[原生入口](android/bridge/player.c) 设置 Mono 的程序集搜索路径，游戏随后加载 `Assembly-CSharp.dll` 等程序集及模组。

## 构建环境

目标设备为支持 `arm64-v8a` 和 OpenGL ES 3 的 Android 8.0（API 26）或更高版本设备。

| 项目 | 构建所用版本或要求 |
| --- | --- |
| 游戏输入 | KSP 1.12.5.3190，Linux x86-64 简体中文版。使用干净的游戏目录，程序集校验值见 [stock.json](native/stock.json)。 |
| 主机 | Windows x64、PowerShell、Git。建议为源码、工具缓存和输出预留至少 40 GiB 可用空间。 |
| Unity | 2019.4.41f2，安装 Android Build Support、Android SDK & NDK Tools 和 OpenJDK。首次构建前确认编辑器能正常启动。 |
| Windows Android 工具链 | Android SDK Platform 35、Build Tools 35.0.0、NDK 27.2.12479018。将 `ANDROID_HOME` 指向 SDK 根目录。 |
| Java 与 Gradle | JDK 17 或 21、Gradle 8.9，项目使用 Android Gradle Plugin 8.7.3。 |
| 托管构建 | .NET SDK 8、Mono.Cecil 0.11.6、AssetsTools.NET 3.0.4。NuGet 依赖由构建脚本获取。 |
| 资源构建 | Python 3.12，带 `venv` 和 `pip`。脚本在项目内安装 UnityPy 1.25.4 和 lz4 4.4.5。 |
| Mono 交叉编译 | WSL 2 中名为 `Ubuntu` 的 x86-64 发行版，或独立的 x86-64 Ubuntu 主机。脚本使用固定版本的 [Unity Mono 源码](https://github.com/Unity-Technologies/mono/tree/5c72e2513122ba54eb1dcaef03df123ca1a2809b) 和 Android NDK r19c。 |

两套 NDK 分别用于不同的构建步骤。Ubuntu 脚本自行获取 NDK r19c 并校验下载内容，Windows 上的 NDK 27 用于编译随 APK 打包的原生库。首次构建需要联网下载依赖。

## 从源码构建

在 PowerShell 中克隆仓库。将原游戏和 Unity 放在项目目录以外。

```powershell
git clone https://github.com/Nikon117/OpenKSP.git
Set-Location OpenKSP
```

如果目录如下，并且 `ANDROID_HOME` 已设置、`gradle.bat` 在 `PATH` 中或已有 Gradle 8.9 的本地缓存，可以直接运行构建入口。

```text
workspace/
├── KSP/
│   ├── GameData/Squad/
│   └── KSP_Data/Managed/
├── Tools/Unity/2019.4.41f2/Editor/Unity.exe
└── OpenKSP/
    └── Build-Android.ps1
```

```powershell
.\Build-Android.ps1
```

也可以显式指定路径。`-Game` 指向包含 `GameData` 的游戏根目录，`-Editor` 指向包含 `Unity.exe` 的目录。

```powershell
$paths = @{
    Game   = 'D:\Games\KSP'
    Editor = 'D:\Unity\2019.4.41f2\Editor'
    Sdk    = 'D:\Android\SDK'
    Gradle = 'D:\Gradle\gradle-8.9\bin\gradle.bat'
}
.\Build-Android.ps1 @paths
```

### 编译流程

1. **准备 ARM64 运行库。** 缺少 Mono 时，入口脚本调用 WSL 中的 [build_arm64.sh](tools/interop/build_arm64.sh)，获取并校验 Mono、BDWGC、libatomic_ops 和 NDK，编译共享库并导出头文件。
2. **准备托管程序集。** [Inspect.ps1](Inspect.ps1) 读取原版文件清单。[MonoStage](tools/MonoStage/) 将游戏、引擎和 OpenKSP 的程序集组织到构建目录。
3. **导出 Unity 工程。** [Export-Native.ps1](Export-Native.ps1) 生成 ARM64 Android Player 工程。NDK Clang 随后编译桥接库并核对导出接口。
4. **生成游戏数据。** 构建脚本处理场景、着色器和资源包，再由 [build_game_data.py](tools/build_game_data.py) 将托管程序集与游戏数据打包。
5. **生成 APK。** [Build-MonoGame.ps1](Build-MonoGame.ps1) 调用 Gradle 构建 APK，并验证签名、对齐、目标 ABI 及包内文件。

需要重新编译 Mono 时使用 `-RebuildMono`。已有 Python 环境可以通过 `-AssetsPython` 指定其 `python.exe`。`-Offline` 只控制 Gradle 的离线模式。

使用独立 Ubuntu 主机时，在同一版本的仓库中以普通用户执行以下命令。将生成的 `.local/unitymono2019/include/` 和 `.local/unitymono2019/arm64-v8a/` 复制到 Windows 项目的相同位置，再运行 PowerShell 入口。

```bash
bash tools/interop/build_arm64.sh
```

## 运行与模组

构建完成后需要两份本地输出。

| 输出 | 用途 |
| --- | --- |
| `out/OpenKSP-MonoGame-arm64.apk` | ARM64 应用，包含 Unity Player、桥接库、Mono 运行库和场景资源。 |
| `out/OpenKSP-Data-arm64.zip` | 游戏数据，解压后顶层为 `KSP/`。 |

安装 APK 后，将数据包中的整个 `KSP/` 目录放入设备的 `Android/data/org.openksp.monogame/files/`，再启动游戏。确认目录结构如下。

```text
Android/data/org.openksp.monogame/files/KSP/
├── KSP_Data/Managed/Assembly-CSharp.dll
├── GameData/Squad/
├── Ships/
└── saves/
```

安装模组前完全退出游戏。将模组发行包中 `GameData` **里面的内容**合并到上述 `KSP/GameData/`，保留大小写、目录层级和依赖。可以直接使用与该版 KSP 兼容的纯托管 DLL 模组，无需重新编译 APK。若模组包含原生库，该库还需提供 Android ARM64 版本。

## 许可

OpenKSP 自有源码和原创资源采用 [GNU GPL 第 3 版或任何后续版本](LICENSE)（[GPL-3.0-or-later](https://spdx.org/licenses/GPL-3.0-or-later.html)）。你可以选择自由软件基金会发布的第 3 版，或其后发布的任何版本。

KSP、Unity 和第三方组件由各自权利人授权。请勿将本地游戏文件、APK、游戏数据包或签名材料提交到仓库。第三方声明见 [资源导入库许可](native/bundleimport/NOTICE.md) 和 [Barlow 字体许可](art/touch/Barlow-OFL.txt)。

技术参考包括 [IL2CPP2MONO](https://github.com/MelvinShwuaner/IL2CPP2MONO) 和 [Unity Mono](https://github.com/Unity-Technologies/mono)。
