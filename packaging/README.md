# Windows 打包与验证

## 公开版 Public

在干净的完整克隆中使用 PowerShell 7、.NET SDK 10.0.405、Python 3.12 和 7-Zip。从项目根目录执行。若已准备好本地 NSIS 3.13，跳过第一步。

~~~powershell
./build/PrepareNsis.ps1
$out = 'artifacts/Public-0.2.12'
./build/Release.ps1 -Public -OutputDir $out
./tests/NativeCore/VerifyPackages.ps1 -Public -PackageDir $out
./packaging/source.ps1 -OutputDir $out
python -B build/database/Sources.py --version 0.2.12 --output "$out/YumeCream-0.2.12-DatabaseSources.zip"
./build/PublicAssets.ps1 -OutputDir $out
~~~

`Release.ps1` 无参数时同样选择 Public。生成的安装包和便携包都不含字体、播放库、独立编解码器或自带运行时。构建目录相互隔离。NSIS 只写当前用户目录，拒绝直接覆盖便携数据或原自包含版本。先做完整备份，再卸载旧版。静默安装不会启动配置向导或下载资源。

`VerifyPackages.ps1` 解包并比较安装载荷和便携文件。便携包多一个空的 `portable.flag`。`PublicAssets.ps1` 核验项目源码与当前提交、数据库来源与应用 DLL、安装器与 ZIP 清单、字体资源和配置入口。成品目录只留以下五个文件。构建命令不发布到 GitHub。

- `YumeCream-0.2.12-Public-Setup.exe`
- `YumeCream-0.2.12-Public-Portable.zip`
- `YumeCream-0.2.12-Source.zip`
- `YumeCream-0.2.12-DatabaseSources.zip`
- `SHA256SUMS.txt`

请将两份对应源码与校验值和同版二进制保存在同一下载位置，详见[分发记录](../LICENSE-AUDIT.md)。不从运行过的目录打包，不附加本机字体、播放器组件或个人资料。

## 播放组件和字体

- 启动程序不会触发下载。仅在安装时选配、设置或首次播放时由用户确认。完全离线模式下只允许本机导入。配置不进导出和备份。
- 组件的来源和版本见[用户手册](../USAGE.md#播放和字体)。只允许固定的下载地址、长度和 SHA-256。上游压缩包可由系统 tar 解压，也可导入已解压的目标 DLL。固定自编版本需完整的 35 个文件。更换来源或编译参数后，必须重新核验和更新源码内的固定值。不能根据用户的清单动态授权 DLL。
- `dotnet run --project tests/LocalCore -c Release` 在隔离目录离线验证文件检查、网络规则和取消。追加 `-- --download` 可测试真实网络路径，追加 `-- 文件路径` 验证已取得的压缩包或本机 DLL。具体字体检查见[字体说明](../src/Fonts/README.md)。
- 向主线推送时，在临时 Windows 主机上执行 Public 安装和卸载验证，不在日常电脑更改安装状态。

## Personal 自用包和内部 Lean 构建

自用包保留自编内核、内嵌 MiSans 与自带运行时。已阅读并接受小米许可的维护者可参考[开发指南](../DEVELOPMENT.md)和[自编内核说明](../build/native/README.md)准备依赖。使用专门的输出目录。

~~~powershell
./build/get-mpv.ps1 -CoreDir artifacts/local-core
./build/Release.ps1 -Personal -CoreDir artifacts/local-core -OutputDir artifacts/Personal
./tests/NativeCore/VerifyPackages.ps1 -PackageDir artifacts/Personal -Gpu
~~~

内部 Lean 构建选用 `-Lean`，不捆绑字体和运行时，仍带自编内核。上述两种构建不用于 Public 发行。播放测试需在 PATH 中提供可生成 H.264、HEVC、AV1、AAC 样本的 ffmpeg。测试编码器不随程序提供。
