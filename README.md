# VRC Avatars

适用于 Unity 6 的 Selestia 和 Shinano 工程源码。

本仓库提供九套 Selestia 与三套 Shinano 的组合定义、模块和 Windows SDK 构建检查。请先阅读所购商品的使用条款。此源码不附带模型、服装、贴图、面捕网格、原始场景、SDK 源文件或真实发布身份，未授予任何第三方素材权利。

此外，Selestia 的断罪水手服、Shinano 的七套单装和八套合一衣柜是未绑定的本地草稿，不在上述十二个发布目标中。完成恢复后，在 Unity 中分别使用 `Selestia/Wardrobe/Prepare Danzai Sailor Draft`、`Tools/Shinano Wardrobe/Prepare All 7 Single Outfits` 或 `Tools/Shinano Wardrobe/Prepare All-8 Wardrobe`。首次准备水手服会创建缺失的拟合预制件和控制器，不会覆盖已有拟合。构建已绑定的场景不需要先保存升级后的场景；请勿在复检用的工作目录中改写它们。

**复现限制**　购买商品后还需要同版本的授权创作输入、拟合文件和自己的蓝图绑定。它们没有公开下载地址。首次使用可以先运行下方预检，查看 25 个商品页面和缺失的输入。不要为复现本工程而在缺少其余输入时购买商品。

## 先确认输入

* 使用 [固定版本](ProjectSettings/ProjectVersion.txt) 的 Windows Unity、Python 3.14、Git、Windows bsdtar 和 vrc-get。先在自己的 VCC 中配置获得授权的私有 VPM 清单。不要将请求头写进仓库。
* [原始商品锁](Packages/unitypackage-lock.json) 固定 25 个商品中的 44 个 UnityPackage（以 seekable `.tzst` 和未压缩 `.unitypackage` 为基准，同时保留原购包 `purchase` 摘要）。可直接使用匹配的原购 UnityPackage 或未压缩 UnityPackage；锁中另有 `purchase.container` 的包也可直接提供对应的 ZIP 或 RAR。文件名和所在子目录不限。也支持本地 `.tzst` 资料库或 `booth-worker` 按内容 SHA-256 拉取。请自行取得匹配的商品和版本。
* [创作输入清单](Packages/authoring-inputs.json) 固定中性模板、序列化资源、VPM 补丁与种子文件和导入规则。需自行提供匹配且有权使用的 `UserSettings/authoring-inputs.tar`，或在准备命令中加上 `--licensed-project $env:LICENSED_PROJECT` 读取同一版本的授权工程。
* [拟合覆盖包](Packages/avatar-overlay.json) 包含 84 张 PNG、2 个拟合网格及元数据。使用工具生成的未压缩 TAR，不要自行改变压缩或路径。将已授权的包放在 `UserSettings/avatar-overlay.tar`，或从已完成拟合的同版本工程运行 `python -B -m Tools.UnityPackages.overlay --from-project $env:LICENSED_PROJECT`。不能用占位网格或跳过哈希来替代缺失内容。
* 使用独立的 `UserSettings/AvatarReleaseBindings.json`，其中 `version` 为 1，`authorId` 为自己的 VRChat 用户 ID，`blueprints` 为从全部维护键到各自已有蓝图 ID 的映射。用 `python -B -m Tools.AvatarRelease.build_tests --plan` 查看键。每个蓝图需属于同一指定账号。配置不含密码。

## 准备和验证

从仓库根目录执行，恢复期间关闭 Unity 和 VCC。将 `PURCHASES` 指向专门存放购买文件的本机目录。工具按文件大小和 SHA-256 查找匹配项，不跟随链接。指定该目录时，商品包缺失会中止恢复。若已备有 `.tzst` 资料库，也可把下方两处 `--purchases-dir $env:PURCHASES` 换成 `--booth-dir $env:BOOTH_DIR`。未指定本地目录时，商品包按未压缩 `.unitypackage` 的 SHA-256 从 `BOOTH_WORKER_URL` 拉取（启用 Cloudflare Access 时一并设置 `CF_ACCESS_CLIENT_ID` 和 `CF_ACCESS_CLIENT_SECRET`）。环境变量 `AVATAR_COMPANION_URI` 与 `AVATAR_OVERLAY_URI` 可分别指定文件来源，支持本地文件和受限 HTTPS。使用本机目录时不需要上传任何内容。

```powershell
python -B -m Tools.PublicProject.prepare --preflight --purchases-dir $env:PURCHASES
python -B -m Tools.PublicProject.prepare --purchases-dir $env:PURCHASES
python -B -m Tools.PublicProject.prepare --check
python -B -m Tools.AvatarRelease.build_tests --targets all --isolate
```

第一条命令只读取本机文件，不解包、不访问网络。未匹配的文件、未提供的身份或无法离线验证的远端来源会返回非零退出码。预检不确认 VPM 清单访问权或远端蓝图所有权。确认输入可用后再执行后续命令。准备过程依次检查本地身份、创作输入、VPM 及补丁、原包、拟合文件和工作场景。首次准备会从已安装的 VRCFury 中提取并校验 `com.vrcfury.temp` 的包清单，避免 Unity 首次导入时改写 UPM 锁。`--check` 不下载或安装任何内容。只有最后一条会启动 Unity 构建。先确认准备与复检成功。安装器拒绝覆盖不匹配的文件。工作场景含有私有 ID，禁止强制提交。构建测试使用新的正式 Win64 SDK 导出和校验回执，不调用上传接口或安装客户端测试。原始日志、包和缓存留在本机。仅在有权访问全部输入的受保护环境中运行真实构建。

全新 Git 检出可以在没有任何付费输入的情况下检查源码与构建目录。

```powershell
python -B -m Tools.PublicProject.verify --checkout
python -B -m Tools.AvatarRelease.build_tests --plan --targets all
python -B -m unittest discover -s Tools/PublicProject
```

提交内容、暂存区、磁盘上的受管文件和脚本执行权限须一致。全新源码目录可通过 `python -B -m Tools.PublicProject.verify --sha256 $env:REVIEWED_DIGEST` 同独立审阅的清单比对。已生成新历史的检出需加 `--checkout`。模板使用固定离线产品标识，首次打开无需绑定 Unity 云项目。清单不能证明再分发授权。不要发布授权输入或以旧仓库历史创建镜像。

## 用 Unity Asset Manager 同步私有输入

维护者在独立的私有 Unity 云项目中存放密文。每个场景或拟合网格独立分组，其余输入按目录分组。第一次生成 age 密钥对时，将私钥直接送到受保护环境的 `UAM_AGE_IDENTITY`，本地发布端只保留公钥。不要把密钥、明文包、云项目配置或 SDK 日志放进 Git 或构建产物。云项目成员可能看见密文与文件大小。请先确认你的授权允许使用此存储。

关闭 Unity。在已获授权的完整工程的 `UserSettings/UnityAssetManager.json` 中设置 `project`（数字组织 ID、斜线和项目 UUID）与 `recipient`（age 公钥）。在这份源码检出中运行以下命令，`LICENSED_PROJECT` 指向该完整工程。

```powershell
python -B -m Tools.PublicProject.uam_tools
python -B -m Tools.PublicProject.asset_manager --sync $env:LICENSED_PROJECT
```

首次同步使用发布者自己的 Unity 浏览器登录。工具先校验所有本地文件与当前清单，只上传变化的加密分组，回读核对后冻结版本。更新输入前先审查相应的文件和归档摘要。未变更的版本不会重复上传。更换接收公钥会重新加密全部分组。旧版本和对应密钥的保留范围决定能否回退。

构建机用同一安装命令准备工具，再执行 `python -B -m Tools.PublicProject.asset_manager --restore`。仅为还原进程注入下表的四项 `UAM_*` 输入。它按清单和接收公钥选择精确的冻结版本，逐组认证并检查每个文件，按原字节重建两个本地 TAR，再走相同的准备和复检流程。恢复过程不需要发布者权限。已有文件与锁不一致时会停止，请先保护自己的更改。

## CI 的信任边界

推送和 PR 会并行执行两项只读检查。Linux 检查源码、语法、清单与合成输入。Windows 使用 Python 3.14 测试路径、启动器、依赖恢复和缓存认证，并在任务摘要记录实际可用 CPU、Unity 工作线程数、物理内存、提交内存和磁盘余量。两项检查均不下载私有包，不使用发布身份、Unity 许可或共享缓存。同一 PR 的更新或关闭会取消旧检查。其他开发分支也只保留各自的最新推送检查，默认分支推送互不取消。公开清单的每次变更都需要复查独立摘要。离线测试只能验证缺失文件在清单中的声明。真实 Windows 任务恢复创作输入后会重新检查原始模板、seed、补丁、VPM、UnityPackage 和本地绑定。

真实 Windows 构建只允许受保护的默认分支 main 的推送或手工触发。启用前，限制默认分支写入、要求有效审查并单独保护工作流、构建代码、清单和本地 Actions。创建仅允许该分支的 `avatar-build-windows` 环境，按需要启用审批。最后将仓库级变量 `AVATAR_BUILD_REPOSITORY_ID` 设置为本仓库的数字 ID。没有这些保护时不要启用。禁止向仓库级或组织级 Secrets 添加这些私有输入。环境中的敏感数据应逐步注入。

| 环境输入 | 用途 |
| --- | --- |
| `UAM_PROJECT`、`UAM_KEY_ID`、`UAM_KEY_SECRET` | 专用云项目与仅有该项目 Asset Manager Consumer 权限的服务账号 |
| `UAM_AGE_IDENTITY` | 单行 age 解密私钥，仅用于核验和还原锁定的创作输入与拟合文件 |
| `BOOTH_WORKER_URL` | `booth-worker` 的 HTTPS 根地址，用于按 SHA-256 拉取未压缩 `.unitypackage` |
| `CF_ACCESS_CLIENT_ID`、`CF_ACCESS_CLIENT_SECRET` | 若 `booth-worker` 启用了 Cloudflare Access，提供对应的 Service Token 凭据 |
| `TRITURBO_VPM_URL`、`TRITURBO_VPM_HEADER` | 私有 VPM 列表与请求头 |
| `AVATAR_RELEASE_BINDINGS` | 本机绑定文件的等价 JSON |
| `UNITY_CACHE_KEY` | 单独生成的 32 字节随机密钥，以 64 位十六进制书写。缺失时只执行冷构建 |
| `UNITY_LICENSING_CONFIG` 或 `UNITY_EMAIL`、`UNITY_PASSWORD` 及适用时的 `UNITY_SERIAL` | Unity 许可。仅按自己的授权使用一种方式 |

[安全使用 GitHub Actions](https://docs.github.com/en/actions/reference/security/secure-use) 和[缓存访问范围](https://docs.github.com/en/actions/reference/workflows-and-actions/dependency-caching)说明了工作流与默认分支缓存的信任风险。三类缓存都只传送经 AES-256-GCM 认证的密文，分别绑定仓库、兼容性标识、密钥及版本。无效密文只能导致冷启动。不要上传明文缓存、日志、构建包、私有下载或发布资料。托管机器的激活和归还步骤会调用原生许可工具，在同机运行的不可信进程可能看到命令参数。

[标准 Windows 托管规格](https://docs.github.com/en/actions/reference/runners/github-hosted-runners)列出的公共仓库为 4 个逻辑 CPU 和 16 GB 内存，私有仓库为 2 个逻辑 CPU 和 8 GB 内存，表列 SSD 均为 14 GB。实际余量以工作流输出为准。后台构建按进程可用 CPU 数减一分配 Unity 工作线程，最少使用一个。保留受控分页空间、单一排队组、全新 SDK 导出、回执和每个目标的包校验。用相同版本、同一目标集分别记录未命中与命中时的机器规格、初次刷新、全部 SDK 耗时和许可归还结果。

若接入 UBA，只允许可信检出。另行设置 `AVATAR_UBA_PROJECT` 和 `AVATAR_UBA_TARGET` 核对目标。启用 Windows Content-only，使用 `Tools/BuildAutomation/pre-build.sh` 和 `post-build.sh`，校验非零退出码。UBA 提供 Editor 和许可。GitHub 和 UBA 不共享凭据。
