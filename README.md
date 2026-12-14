<p align="center">
  <img src="src/WitchDrawer.App/Assets/app.png" alt="PODO" width="96" height="96" />
</p>

<h1 align="center">PODO</h1>

<p align="center">
  原生 WPF Windows 桌面工作台——文件收纳盒、项目管理、周计划与 PaperTodo 桌面纸片。
</p>

<p align="center">
  <img src="docs/images/witchdrawer-desktop-showcase.png" alt="PODO 桌面展示" />
</p>

---

## 收纳盒

| 类型 | 定位 | 文件存放 | 删除条目 | 删除盒子 |
| --- | --- | --- | --- | --- |
| **普通收纳盒** | 托管式文件盒，支持现代/像素风格、盒内新建/改名/粘贴与跨盒移动 | `Boxes\{BoxId}\` | 移入回收站保留 30 天 | 还原回原目录或桌面 |
| **目标收纳盒** | 双向绑定硬盘现有文件夹，实时监听外部文件变动 | 绑定的真实文件夹 | 从原目录移入回收站 30 天 | 仅解除绑定，原文件不动 |
| **映射收纳盒** | 快捷路径引用，支持网格/列表切换，不移动源文件 | 仅记录绝对路径 | 仅移除引用，原文件不动 | 仅删除引用，原文件不动 |
| **抽屉收纳盒** | 紧凑封面收纳，超出容量自动折叠至二级抽屉浮窗 | `Boxes\{BoxId}\` | 移入回收站保留 30 天 | 还原回原目录或桌面 |
| **项目收纳盒** | 管理阶段与模块，四边挂载文件盒与纸片；两盒重叠自动归组为**项目文件夹** | 本地 SQLite | — | 仅删项目记录；归档时连同关联内容收起 |

## 工作台能力

- **桌面纸片（PaperTodo）** — 独立待办与 Markdown 笔记纸片，支持图片粘贴、置顶、边缘胶囊折叠与集中管理，与主程序共享单实例与系统托盘。
- **周计划** — 七天上午/下午时段排期（每时段最多 3 项），与待办纸片共用完成状态并继承项目归属，支持独立桌面浮窗、锁定与收起。
- **文件对话框访问窗** — 在系统打开/保存窗口旁自动吸附托管与绑定目录，一键跳转。
- **系统监控挂件** — 轻量贴桌面浮窗，实时显示 CPU、内存、上传/下载网速、系统盘占用、开机时长与电池电量（台式机自动隐藏），支持紧凑横条/标准卡片切换、位置锁定与临时置顶。
- **快捷搜索与桌面体验** — `Ctrl+Alt+W` 跨盒搜索与打开；提供暗黑曜石、清透雅致、全透水晶三套主题，支持四档图标大小、文件名显隐、应用内回收站、Windows 桌面图标显隐、开机自启与 GitHub Releases 检查更新。

## 开发与构建

环境：Windows 10/11 · .NET 10 SDK（`WPF` · `Win32 API` · `SQLite` · `CommunityToolkit.Mvvm` · `xUnit`）

| 操作 | 方式 |
| --- | --- |
| 日常启动（自动构建） | 双击 [启动PODO.cmd](启动PODO.cmd) |
| 本地调试运行 | `.\dev.ps1` |
| Release 构建 | `.\build.ps1` |
| 构建与测试 | `dotnet build WitchDrawer.sln` / `dotnet test WitchDrawer.sln` |

## 目录结构

```text
WitchDrawer.sln
src/
  WitchDrawer.App/          WPF 主界面、桌面浮盒、周计划、文件访问窗与集成的 PaperTodo
  WitchDrawer.Core/         领域模型、SQLite 持久化、文件/回收站与更新服务
  WitchDrawer.Native/       Win32 窗口、全局快捷键、Shell 打开与文件对话框监听
  PaperTodo.NotifyIconWpf/  系统托盘图标组件
tests/
  WitchDrawer.App.Tests/         WPF 界面、交互与集成测试
  WitchDrawer.Core.Tests/        存储、同步、回收站与更新测试
  WitchDrawer.Performance.Tests/ 拖拽性能测试
installer/                  Inno Setup 安装脚本
```

```text
%LocalAppData%\PODO\
  podo.db                   收纳盒、项目与设置数据库（WAL）
  Boxes\{BoxId}\            普通/抽屉收纳盒托管文件
  Recycle\{EntryId}\        应用内回收站（保留 30 天）
  PaperTodo\data.json       待办与笔记纸片数据
  PaperTodo\weekly-plan.json 周计划排期与浮窗状态
  PaperTodo\note-assets.lmdb 笔记图片资源
  logs\                     运行日志
```

## 协议与致谢

本项目采用 **CC BY-NC-SA 4.0** 开源：二次修改需注明原作者 **Thewitchcat**，禁止商用，衍生作品须以相同协议开源。

- **[WitchDrawer](https://github.com/witchscottishfoldcat/WitchDrawer)** — 桌面收纳盒与项目架构基础来源。
- **[PaperTodo](https://github.com/snownico0722/PaperTodo)** — 待办与 Markdown 笔记纸片集成，适用 [THIRD-PARTY/PaperTodo-LICENSE.md](THIRD-PARTY/PaperTodo-LICENSE.md)。
- **[Hardcodet WPF NotifyIcon](https://github.com/hardcodet/wpf-notifyicon)** — 系统托盘能力（MIT），见 [THIRD-PARTY/Hardcodet.Wpf.NotifyIcon-LICENSE.md](THIRD-PARTY/Hardcodet.Wpf.NotifyIcon-LICENSE.md)。
- **[PoggetCore](https://github.com/EnderMo/PoggetCore)** — 文件对话框访问窗交互灵感（独立实现，非运行依赖）。

PODO 并非上述项目的官方版本，亦不代表原作者背书。
