# Windows 打包和验收

两种安装方式都从同一份发布目录生成。安装程序负责快捷方式及卸载，便携包内的空文件 `portable.flag` 让程序把资料存放在本地目录。内置思源黑体。可选 MiSans 由用户在本机获取。两者都需要微软 .NET 10 桌面运行时 x64。

同一目录还包含独立进程 `YumeCream.Mini.exe` 及配套的 DLL、依赖清单和运行时配置。小窗和主应用共享同一套核验过的播放库，各自的程序集均内嵌对应的原生库清单。主应用不引用小窗程序集，小窗不引用主应用或数据库。主工程构建会同时生成两者。小窗单独内嵌经审核的思源黑体 Regular，主程序保留三种字重。双方不打包 MiSans 文件。见[小窗字体决策](../docs/adr/0008-mini-typography.md)。准备候选版本时，同步更新 `src/AnimeDesk.csproj` 与 `mini/YumeCream.Mini.csproj` 的版本号。若缺失小窗组件、版本不一致或小窗引入额外依赖，打包会中止。

## 构建并验证

按[开发指南](../DEVELOPMENT.md)准备 Windows x64、.NET SDK、PowerShell 7、Python 及所需依赖。确保 7z.exe 和生成测试片所需的 ffmpeg.exe 位于 PATH。候选输出目录必须为空或不存在。第一次先准备 [播放内核](../build/native/README.md) 和 NSIS。已经准备好时跳过前两行。

~~~powershell
./build/get-mpv.ps1
./build/PrepareNsis.ps1
$v = ([xml](Get-Content -Raw src/AnimeDesk.csproj)).Project.PropertyGroup[0].Version
$out = "artifacts/Release-$v"
./build/Release.ps1 -OutputDir $out
./tests/NativeCore/VerifyPackages.ps1 -PackageDir $out
./tests/ReleaseGuard.ps1 -PackageDir $out
~~~

打包前检查发布目录、程序集内的清单、所有播放库文件、运行时依赖和版权声明。在带显卡的机器可给验证脚本追加 `-Gpu`。安装、重装、卸载和保留资料测试由 GitHub 托管的临时 Windows 主机执行，勿在个人电脑上运行安装生命周期测试。

## 准备完整发行目录

在对应提交的干净完整克隆上工作。按[内核归档说明](../build/native/README.md)生成本轮编译所用的 `CoreSources.zip`，放在独立输入目录 `artifacts/Inputs-版本号`。随后生成[数据库源码](../build/database/README.md)和项目源码，执行最终核验。

~~~powershell
$inputs = "artifacts/Inputs-$v"
$db = "$inputs/YumeCream-$v-DatabaseSources.zip"
python -B build/database/Sources.py --version $v --output $db
./build/PrepareAssets.ps1 -OutputDir $out -CoreSources "$inputs/YumeCream-$v-CoreSources.zip" -DatabaseSources $db
~~~

最终目录仅含同一版本的 Setup.exe、Portable.zip、Source.zip、CoreSources.zip、DatabaseSources.zip 和 SHA256SUMS.txt。`PrepareAssets.ps1` 仅在全部检查通过后首次写出校验清单。已生成的目录不得补写或混入新文件。发布前从同一个干净提交用 `./build/PublicAssets.ps1 -OutputDir $out` 只读复核。使用自定义内核目录时，须向打包、测试和归档脚本传入同一个 `-CoreDir`。

为下游提供同一下载位置的完整源码、构建脚本、补丁及许可说明。不要上传运行后的程序目录、字体、本地片库或测试日志。上述命令只生成和检查本机文件。
