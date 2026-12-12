# Il2CppDumper for Gunfire Reborn

用于 Windows x64 版《枪火重生》。工具直接读取游戏安装文件，在本机解密 IL2CPP 元数据并导出类型和方法信息。运行时可以关闭游戏，无需安装 BepInEx。

## 一键导出

1. 从 [Releases](https://github.com/xieemengxin/Il2CppDumper-GunfireReborn/releases/latest) 下载 Windows x64 包，解压到游戏根目录下的 `Il2cppdumper` 文件夹，让 `Dump-Gunfire.bat` 与 `runtime` 位于同一层。
2. 双击 `Dump-Gunfire.bat`。工具放在其他位置时，也可以把包含 `GameAssembly.dll` 的游戏根目录拖到批处理上。
3. 完成后打开工具目录中的 `output\dump-日期-时间-毫秒`。每次运行使用独立目录。

| 输出 | 内容 |
| --- | --- |
| `global-metadata.dat` | 解密并修复表头的 IL2CPP 元数据 |
| `dump.cs` | 类型、字段、方法签名及地址 |
| `il2cpp.h`、`script.json`、`stringliteral.json` | 静态分析使用的类型、符号及字符串 |
| `DummyDll\` | 可供反编译器浏览的 .NET 程序集，方法实现仍在游戏原生二进制中 |

## 命令行与构建

批处理可接收游戏根目录和新的输出路径两个参数。示例在工具目录下运行。

```bat
Dump-Gunfire.bat "D:\SteamLibrary\steamapps\common\Gunfire Reborn" "D:\Dumps\Gunfire-001"
```

发布包自带 .NET 运行时。使用源码时需要 .NET 8 或更新的 SDK，首次双击批处理会先还原依赖并构建。手动构建命令如下。

```bat
dotnet publish Il2CppDumper\Il2CppDumper.csproj -c Release -r win-x64 --self-contained true -o runtime
```

解密器从当前安装的 `GameAssembly.dll` 定位密钥，读取 `Gunfire Reborn_Data\il2cpp_data\Resources\Firmware.dll-resources.dat` 清单，按清单解密分片并修复元数据表头。若游戏更新改变了格式，失败的批处理返回非零退出码，控制台显示出错位置。指定已存在的输出目录也会报错。

## 源码来源

导出器基于 [Perfare/Il2CppDumper](https://github.com/Perfare/Il2CppDumper/tree/4741d46)，按根目录的 MIT 许可证分发。独立解密库取自 GFMod 1.70.3 随附的 [BepInEx 枪火重生分支](https://github.com/xieemengxin/Bepinex-GunfireReborn)，本项目将其入口改为离线读取。库源码与 LGPL 2.1 许可证位于 [GunfireMetadata](GunfireMetadata/)，发布包内可单独替换同名 DLL。
