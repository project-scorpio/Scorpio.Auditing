# 构建、版本与发布

本文说明 `Scorpio.Auditing` 两个包的本地构建、覆盖率、独立版本号和 GitHub Actions 发布流程。当前仍是预览阶段：真实 GitHub Actions 的 `main` 构建已通过，并用 `SONAR_TOKEN` 完成 SonarCloud 扫描；2026-12-20 修正覆盖率与扫描范围、补充边界测试后，SonarCloud 质量门禁为 `OK`，总体覆盖率 `87.4%`。云端 `dev`/tag 发布以及向 nuget.org、MyGet 的真实推送尚未执行，发布路径目前只由本机环境变量模拟与本地源推送验证。

## 入口与参数

需要一个可执行的 PowerShell（Windows PowerShell 5.1 或 PowerShell 7）或 Bash。脚本把 `build.config` 中的 `DOTNET_VERSION=10.0.100` 当作最低版本：系统中当前的 `dotnet --version` 已满足时沿用系统 SDK，缺失或过旧时才把该版本安装到仓库本地 `.dotnet/` 并临时放到 `PATH` 前面，不会修改系统级 SDK。

```powershell
./build.ps1 --openCoverage=false
./build.ps1 --target=Build --configuration=Release
./build.ps1 --target=Clean
```

```bash
./build.sh --openCoverage=false
```

`build.cmd` 只是 `build.ps1` 的 Windows 包装，参数同样转发给 Cake。脚本会先读取 `build.config` 的 `DOTNET_VERSION`，再执行 `dotnet tool restore` 和 `dotnet-cake --bootstrap`，最后运行 `build.cake`。工具固定为 `.config/dotnet-tools.json` 中的版本：Cake 6.2.0、ReportGenerator 5.5.11、SonarScanner 12.2.0。

Cake 参数使用 `--target=...`、`--configuration=...` 形式；`--configuration` 未指定时，本地为 `Debug`，CI 为 `Release`。

| 目标 | 本地显式调用 | GitHub Actions | 作用 |
| --- | --- | --- | --- |
| `Clean` | 运行 | 运行 | 清理 `src` / `test` 的 `bin`、`obj`，以及 `artifacts/`、`TestResults/`、`.coverreports/` |
| `Build` | 运行 | 由 Sonar 阶段调用 | 按项目依次构建 `src/**/*.csproj`、`test/**/*.csproj`；本地默认 `Debug` |
| `Test` | 运行 | 由 Sonar 阶段调用 | 用 `net10.0` 运行两个测试项目、收集 OpenCover 覆盖率并生成 HTML 报告 |
| `Sonar` | 跳过 | 运行 | 有 `SONAR_TOKEN` 时执行 begin → Build/Test → end；没有令牌时记录警告，回退为 Build/Test |
| `Package` | 跳过 | 仅 tag 或 `dev` 分支且非 PR 时运行 | 把整个解决方案打包为 `artifacts/*.nupkg` 与 `*.snupkg` |
| `Publish` | 跳过 | 仅 tag 或 `dev` 分支且非 PR 时运行 | 把已生成的包推送到 NuGet 源 |
| `Default`（默认） | 运行 Clean → Build → Test 及报告 | 运行 Sonar（随后按条件 Package/Publish） | 根 `build.cake` 的默认依赖入口 |

本地默认目标不会执行 Sonar、打包或发布，这些目标只是因条件不满足而不进入依赖链，构建整体仍然成功。如果显式传 `--target=Package` 或 `--target=Publish`，Cake 会因目标被条件跳过而报 `Could not reach target 'Package' since it was skipped due to a criteria.` 并以非零状态退出；这属于预期行为。本地要检查包元数据可直接对项目执行 `dotnet pack`，或在设置好 GitHub Actions 环境变量后模拟流水线（见[验证记录](verification.md)）。

`Build` 直接按项目调用 `dotnet build`，不通过解决方案构建。原因是同级 Core 位于本解决方案目录之外：实测对 `Scorpio.Auditing.sln` 传 `-c Release` 时，跨目录的 `ProjectReference` 可能仍以 `Debug` 构建；逐项目调用可让本地项目引用正确继承 `Release`。CI 日志应确认 `Scorpio.Core` 输出在 `bin/Release` 下。

### 测试与覆盖率

`Test` 使用 `coverlet.runsettings`，以 XPlat Code Coverage 的 OpenCover 格式写入 `TestResults/**/coverage.opencover.xml`。配置只包含 `Scorpio.Auditing` 与 `Scorpio.Auditing.AspNetCore` 两个自有产品程序集，排除测试工程及 CI 检出到同级目录的 `Scorpio.Core`。ReportGenerator 使用正向 `-assemblyfilters:+Scorpio.Auditing;+Scorpio.Auditing.AspNetCore`，因此 `.coverreports/index.html` 不再显示 Core 或测试基础设施。本地默认完成后会调用系统默认程序打开报告；自动化环境请传 `--openCoverage=false`。任一测试失败、没有覆盖率文件或 ReportGenerator 失败都会让构建失败。

### SonarCloud

Sonar 阶段只读取环境变量 `SONAR_TOKEN`，不会把令牌拼到命令行或打印。项目键为 `project-scorpio_Scorpio.Auditing`，组织为 `project-scorpio`，OpenCover 报告路径同时写入 scanner 参数。`sonar.exclusions` 排除构建产物、工具目录与 CI 检出到同级目录的 `Scorpio.Core`，`sonar.coverage.exclusions` 排除没有 .NET 覆盖率语义的 `build.ps1`、`build.sh`、`build.cmd`。PR 构建传入 `sonar.pullrequest.key`；在 GitHub Actions 上还会显式传入 `sonar.pullrequest.branch` 与 `sonar.pullrequest.base`（手动传入任一 PR 参数会关闭 scanner 的自动探测）；非 PR 且分支不是 `main` 时才传入 `sonar.branch.name`，`main` 推送作为项目主分支分析。已在真实 GitHub Actions 中使用 `SONAR_TOKEN` 完成 `main` 扫描（`ANALYSIS SUCCESSFUL`）；2026-12-20 修复后质量门禁为 `OK`，详情见[验证记录](verification.md)。

## 依赖模式

`Directory.Build.props` 根据是否存在同级 Core 源项目自动选择：

- **本地项目模式（默认在含 Core 的完整工作区）**：`Scorpio.Auditing` 通过 `ProjectReference` 引用 `../Scorpio.Core/src/Scorpio/Scorpio.csproj`；`Scorpio.Auditing.AspNetCore` 引用本仓库的 `Scorpio.Auditing` 项目。修改 Core 或审计源码后重新构建即可，不需要先发布包。
- **NuGet 包模式（独立 checkout / 可选验证）**：通过 `PackageReference` 还原 `Scorpio` 的固定版本（当前 `ScorpioNuGetVersion=0.1.5`）以及 `Scorpio.Auditing` 的当前版本（当前 `0.1.5-preview.1`）。可用 `-p:UseLocalProjectReferences=false` 显式强制，或用 `-p:UseLocalProjectReferences=true` 显式保持项目模式。

两种模式最终生成的 `.nuspec` 都把包依赖声明为版本化 NuGet 依赖，而不是项目路径：`Scorpio.Auditing` 依赖 `Scorpio 0.1.5`，`Scorpio.Auditing.AspNetCore` 依赖同一构建版本的 `Scorpio.Auditing`。`--target=Package` 沿用此前构建选定的模式，因此不会在打包阶段偷偷切换依赖模式。

包模式需要 NuGet 源中已经存在对应版本。**当前 nuget.org 公开的 `Scorpio` 最新为 0.1.2，0.1.5 尚未发布**；在完整本地工作区做包模式验证时，需要把同级 Core 生成的本地 feed（`.local-feed015/`，包含 `Scorpio.0.1.5.nupkg` 与 `Scorpio.Utilities.0.1.5.nupkg`）加入还原源，同时提供 `Scorpio.Auditing.0.1.5-preview.1.nupkg`。仓库的 `nuget.config` 只配置了 nuget.org，因此真实 GitHub Actions 构建不应依赖尚未公开的包，而是由 `.github/workflows/ci.yml` 的 `Checkout Scorpio.Core v0.1.5` 步骤克隆公开的 `Scorpio.Core` `v0.1.5` tag 到同级目录，使用项目模式。以后升级 Core 时，要同步更新该 tag、workflow 和 `versions.props` 中的 `ScorpioNuGetVersion`。

## 独立版本号

`versions.props` 是唯一版本来源，两个包各有一组 `Major/Minor/Patch/Suffix/Build`，并生成各自的 `VersionPrefix`、`AssemblyVersion` 与 `FileVersion`：

| 包 | 当前前缀 | 当前预发布后缀 | tag 版本 | `dev` 分支示例（build 88） |
| --- | --- | --- | --- | --- |
| `Scorpio.Auditing` | `0.1.5` | `preview.1` | `0.1.5-preview.1` | `0.1.5-preview.1-dev.88` |
| `Scorpio.Auditing.AspNetCore` | `0.1.0` | `preview.1` | `0.1.0-preview.1` | `0.1.0-preview.1-dev.88` |

- 只修改某个包时，只提升该包自己的版本字段。
- `AssemblyVersion` 保持为 `前缀.0`（如 `0.1.5.0`）；`FileVersion` 在 CI 上写入 `前缀.<build number>`；`ProductVersion` 由 SDK 附带构建元数据。
- tag 构建保留 `VersionSuffix` 的已提交值；`dev` 分支的每日构建在已提交后缀后追加 `-dev.<GITHUB_RUN_NUMBER>`。把后缀留空可生成正式版（`0.1.5` / `0.1.0`），此时 ASP.NET Core 包引用同版本前缀的 `Scorpio.Auditing`，不会再生成空的 `-`。
- `Scorpio.Auditing.AspNetCore` 的 NuGet 依赖版本由 `ScorpioAuditingNuGetVersion` 计算，并在每日构建中随 `ScorpioAuditingVersionSuffix` 的覆盖值变化，因此两个每日包可以互相解析；`ScorpioNuGetVersion` 是独立的外部依赖钉住值，不跟随审计包版本。

修改版本后不需要改 csproj。Cake 的 `Build` 和 `Package` 会把计算后的 `ScorpioAuditingVersionSuffix`、`ScorpioAuditingVersionBuild`、`ScorpioAuditingAspNetCoreVersionSuffix`、`ScorpioAuditingAspNetCoreVersionBuild` 作为 MSBuild 属性传入。

## GitHub Actions

主流水线定义在 `.github/workflows/ci.yml`，旧的 `appveyor.yml` 已移除。Cake 暂时保留对 AppVeyor 环境变量的兼容分支用于过渡，但当前仓库不再由 AppVeyor 触发构建。

workflow 在 `push` 到 `main`、`dev` 或 `v*` tag，以及面向 `main`、`dev` 的 `pull_request` 时运行，也支持 `workflow_dispatch`。单个 job 在 `windows-latest` 上执行：checkout 完整历史，安装 .NET SDK `10.0.100`，把 `Scorpio.Core` `v0.1.5` 克隆到仓库同级目录，运行 `./build.ps1`。workflow 使用 `actions/checkout@v7`、`actions/setup-dotnet@v6`、`actions/upload-artifact@v7`，只有 `contents: read` 权限，PR 的并发运行会自动取消旧运行。

| 触发 | 配置/版本 | 行为 |
| --- | --- | --- |
| 本地运行 | 默认 `Debug`；指定 `--configuration=Release` 可覆盖 | Clean → Build → Test → ReportGenerator；Sonar/Package/Publish 跳过 |
| PR 到 `main` / `dev` | `Release`；不打包 | Sonar（有令牌）或回退 Build/Test → ReportGenerator；不打包、不发布 |
| `dev` 分支非 PR 推送、在 `dev` 上手动触发 | `Release`；追加 `-dev.<GITHUB_RUN_NUMBER>` | Sonar（有令牌）或回退 → Package → Publish；缺少发布密钥时 Publish 失败 |
| `v*` tag 推送 | `Release`；使用已提交后缀 | Sonar（有令牌）或回退 → Package → Publish；缺少发布密钥时 Publish 失败 |
| `main` 推送 | `Release` | Sonar（有令牌）或回退 Build/Test → ReportGenerator；不打包、不发布 |
| 其他分支 | `Release` | Sonar（有令牌）或回退 Build/Test → ReportGenerator；不打包、不发布 |

`Checkout Scorpio.Core v0.1.5` 步骤会在同级目录缺少 Core 源项目时浅克隆 `https://github.com/project-scorpio/Scorpio.Core.git` 的 `v0.1.5` tag。这使 CI 默认走项目模式，让 ASP.NET Core 包消费本次刚构建的 Auditing，而不是要求先发布同版本包到源。

 构建结束后无论成功或失败，workflow 都用 `actions/upload-artifact@v7` 尝试上传测试与覆盖率报告（`TestResults/**`、`.coverreports/**`）以及包（`artifacts/*.nupkg`、`*.snupkg`）；没有文件时忽略，保留 14 天。artifact 名称带 `run_number` 与 `run_attempt`，同一提交重跑不会覆盖旧尝试。

### 需要在 GitHub 配置的 Secrets

在仓库 `Settings → Secrets and variables → Actions` 中配置（不要提交到仓库）：

| 变量 | 必需性 | 说明 |
| --- | --- | --- |
| `NUGET_API_KEY` | 发布时必需 | NuGet 源 API Key；兼容旧名 `NugetApiKey`；`dev` 推送或 tag 缺少它时 Publish 失败 |
| `NUGET_SOURCE` | 可选 | 包推送源；兼容旧名 `NugetPushUrl`；都未设置时默认 `https://www.myget.org/F/project-scorpio/api/v2/package` |
| `NUGET_SYMBOL_SOURCE` | 可选 | 符号包推送源；兼容旧名 `SymbolsPushUrl`；未设置时沿用 `NUGET_SOURCE` |
| `SONAR_TOKEN` | 可选 | 未设置时跳过 SonarCloud 并回退 Build/Test；设置后执行真实扫描 |

`Publish` 缺少 API Key 会直接失败，不会静默跳过。推送命令为 `dotnet nuget push <package> --source <source> --api-key <secret> --skip-duplicate`，先用普通 `.nupkg`、再用 `.snupkg`；密钥以 `AppendQuotedSecret` 掩码，不写入日志。真实外部推送本次未执行，只以本地目录源模拟验证了命令与参数路径（本地目录源不保存 `.snupkg`）。

## 发布前检查

1. 确认要发布的版本字段和依赖版本已更新，且 `Scorpio.Core` 对应 tag 可访问（或团队另外配置了发布版 Core 的 NuGet 源）。
2. 本地运行 `./build.ps1 --openCoverage=false`，确认 19 个测试（核心 10 + ASP.NET Core 9）和 0 warning/0 error。
3. 在 GitHub Actions 上确认 `Release` 构建输出、`.nuspec` 依赖版本、测试与覆盖率；配置 `SONAR_TOKEN` 后检查最新提交的 SonarCloud 质量门禁。2026-12-20 的真实 `main` 分析与门禁已通过。
4. 先在 `dev` 分支验证每日包名与发布凭据，再由维护者推送 tag 触发正式预览包。当前预览版未上传任何公共源，实际发布仍需维护者配置密钥并执行。
