# 备份与恢复验证

从项目根目录运行，使用 Windows x64、本地 .NET SDK 和 `.work/packages` 中的包。测试通过控制台直接调用应用的 `Store`，在 `.work/data02` 创建独立资料目录。文件占用用于模拟备份目标写入失败，SQLite 页数上限用于触发 `SQLITE_FULL`。两次强制结束的进程均由测试器启动。另在超过 260 个字符的中文路径中检查备份、预览、恢复和重启读取。

```powershell
$env:DOTNET_CLI_HOME=Join-Path $PWD '.work/data02/cli'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:NUGET_PACKAGES=(Resolve-Path '.work/packages').Path
& ./.tools/dotnet/dotnet.exe build ./tests/BackupChecks/BackupChecks.csproj -c Release --source $env:NUGET_PACKAGES -p:NuGetAudit=false --artifacts-path .work/data02/repo-backup-tests
$tester='./.work/data02/repo-backup-tests/bin/BackupChecks/release_win-x64/BackupChecks.exe'
& $tester ./.work/data02
& $tester --exports ./.work/data02
```

自动轮换验证使用八份真实 ZIP，覆盖仅剩一个有效恢复点、缺失或被改写的附件、校验值匹配但 SQLite 损坏、较早的损坏包和其他来源的同名包。今日备份核验失败时必须停止清理，其他无效包不得占用保留名额或被删除。另从 SQLite 注入首页布局的空值、缺省字段、显式空列表和自定义顺序，检查读取、预览、恢复和重启。

导出验证覆盖五种格式的成功覆盖和锁定目标时保留旧文件，并检查写入中途失败、255 字符文件名、Excel 文本转义和分享片单隐私。

旧版本兼容性验证接受 0.1.4 桌面回归生成的 `checkpoint.zip`，其中包含测试作品「潮声来信」。将该测试备份的副本放入 `.work/data02/legacy-014-fixture.zip`，然后以两个进程验证恢复与重开。测试从旧 ZIP 中的 SQLite 记录取得预期内容，并核对恢复后的普通设置、敏感设置重置、片单、观看历史和附件。

```powershell
$fixture='./.work/data02/legacy-014-fixture.zip'
if (!(Test-Path -LiteralPath $fixture -PathType Leaf)) { throw '缺少 0.1.4 测试备份副本' }
$run=New-Item -ItemType Directory -Path (Join-Path $PWD ('.work/data02/legacy-check-'+[guid]::NewGuid().ToString('N')))
& $tester --legacy restore $fixture $run.FullName
& $tester --legacy reopen $fixture $run.FullName
```
