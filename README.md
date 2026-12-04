<div align="center">

<img src="wwwroot/favicon.svg" width="76" height="76" alt="ExamOps" />

# ExamOps

### 把发考、作答、复核和成绩公布，收进一条可审计的流程

**面向企业内网与培训考核的客观题考试平台**

<p>
  <img src="https://img.shields.io/badge/.NET-10.0%20LTS-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10.0 LTS" />
  <img src="https://img.shields.io/badge/Blazor-Interactive%20Server-2563EB?style=flat-square&logo=blazor&logoColor=white" alt="Blazor Interactive Server" />
  <img src="https://img.shields.io/badge/EF%20Core-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt="EF Core 10" />
  <img src="https://img.shields.io/badge/PostgreSQL-17-4169E1?style=flat-square&logo=postgresql&logoColor=white" alt="PostgreSQL 17" />
  <img src="https://img.shields.io/badge/SQL--First-Schema%201.1.0-0F766E?style=flat-square" alt="SQL-first Schema 1.1.0" />
  <img src="https://github.com/tmy2623231/ExamOps/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI" />
</p>

[快速开始](#快速开始) · [核心能力](#核心能力) · [安全与审计](#安全与审计) · [验证](#验证) · [参与贡献](#参与贡献)

</div>

---

> **单工程 · 可离线交付 · 权限边界清晰 · 服务端权威计时**

ExamOps 覆盖组织与题库、组卷发考、在线作答、复核调分、成绩发布和报表导出。基于 **.NET 10 LTS + Blazor Interactive Server + EF Core 10 + PostgreSQL 17** 构建，前端不依赖 CDN，XLSX 与 SVG 二维码均由 .NET 原生实现。

适合企业内部培训、岗位认证和阶段性考核。当前聚焦**单选、多选和判断题**，不包含主观题人工阅卷、题库去重算法或分布式集群能力；应用边界为**单实例 + PostgreSQL**。

## 界面预览

> 支持 **PC 端浅色/深色双主题（刷新持久同步）** 与 **手机端 `375px` 零溢出底部 Tab 导航**，默认勾选 **30 天内免登录** 并支持手机扫码直达快速开考。

| 登录页（30 天免登录） | 运营看板 · 浅色主题 |
| :---: | :---: |
| <img src="wwwroot/img/screenshots/login.png" alt="ExamOps 登录页" width="100%" /> | <img src="wwwroot/img/screenshots/dashboard-light.png" alt="ExamOps 运营看板浅色" width="100%" /> |

| 运营看板 · 深色主题 | 手机端（375px 底部 Tab 导航） |
| :---: | :---: |
| <img src="wwwroot/img/screenshots/dashboard-dark.png" alt="ExamOps 运营看板深色" width="100%" /> | <img src="wwwroot/img/screenshots/mobile-375.png" alt="ExamOps 手机端 375px" width="240" /> |

## 核心能力

### 4 角色极简分工（只为多部门考试设计）

- **管理员**（`PlatformAdmin` / `OrgAdmin`）：系统概览、部门管理、人员管理（不参加考试）。
- **领导**（`Leader` / `Auditor`）：全局统计看板、各部门排行、考试成绩总览（全局只读，不参加考试）。
- **部门账号**（`DeptAdmin` / `ExamManager`）：本部门看板、本部门题库（管理与 Excel 上传）、本部门考试（一键极速发考与进度查看）。
- **考员账号**（`Candidate`）：我的概览、我的考试、历史成绩、在线答题（支持手机扫码与 30 天免登录快考）。

### 从准备到公布，六步走完

1. **组织与题库**：行业组织模板、部门树、岗位预设、员工与题库 XLSX 批量导入。
2. **组卷发考**：四步向导完成选题库、题型分值、时间对象和发布预览；支持固定题组与随机候选题池。
3. **考试下发**：按部门及下级部门批量下发，生成本地 SVG 二维码分享考试安排。
4. **在线作答**：服务端判定倒计时与截止宽限，每 30 秒自动保存，浏览器本地暂存未同步答卷。
5. **复核调分**：记录判分异议与作废申请，保留原始自动分，调分必须填写原因并留存历史。
6. **成绩与报表**：支持 `Latest / First / Highest / Average` 发布策略，按权限导出 CSV/XLSX。

### 关键体验

| 能力 | 实际效果 |
| :--- | :--- |
| 权限感知看板 | KPI、进度、统计图与近期考试按角色和部门数据范围展示 |
| 不可变版本 | 已发布题库和试卷通过新草稿修订，避免误改历史 |
| 成绩保密 | 未发布前隐藏分数与答案，发布后展示最终分、来源答卷和批次 |
| 会话撤销 | 停用账号、改密或权限变化后，在线会话主动下线 |
| 全链路审计 | 写操作、答卷事件、调分与成绩快照完整留痕 |
| 离线友好 | 无前端 CDN，XLSX、二维码和核心算法不依赖外部服务 |

## 快速开始

### 环境要求

- [.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)
- [PostgreSQL 17](https://www.postgresql.org/download/)
- `psql`、`createdb` 命令行工具
- 支持 WebSocket 的现代浏览器

### 1. 获取代码

```bash
git clone https://github.com/tmy2623231/ExamOps.git
cd ExamOps
```

### 2. 创建数据库与应用角色

以下命令以本机 PostgreSQL 管理员 `postgres` 为例。请将 `REPLACE_WITH_A_STRONG_PASSWORD` 替换为独立强密码。

```bash
createdb -h 127.0.0.1 -U postgres examops_db
psql -h 127.0.0.1 -U postgres -d examops_db
```

在 `psql` 中执行：

```sql
CREATE ROLE examops_app LOGIN PASSWORD 'REPLACE_WITH_A_STRONG_PASSWORD';
\q
```

### 3. 初始化数据库

必须按以下顺序执行：先建立表结构与种子数据，最后收紧应用角色权限。

```bash
psql -h 127.0.0.1 -U postgres -d examops_db -v ON_ERROR_STOP=1 -f sql/schema.sql
psql -h 127.0.0.1 -U postgres -d examops_db -v ON_ERROR_STOP=1 -f sql/seed.sql
psql -h 127.0.0.1 -U postgres -d examops_db -v ON_ERROR_STOP=1 -f sql/security.sql
```

数据库 Schema 的单一权威源是 [`sql/schema.sql`](sql/schema.sql)，当前要求版本 **1.1.0**；项目采用 SQL-first，不引入 EF Migrations。

### 4. 注入配置并初始化管理员

PowerShell 示例：

```powershell
$env:EXAMOPS_DB_CONNECTION = "Host=127.0.0.1;Port=5432;Database=examops_db;Username=examops_app;Password=YOUR_APP_DB_PASSWORD;SSL Mode=Disable"
$env:EXAMOPS_ADMIN_PASSWORD = "YOUR_12_TO_128_CHAR_ADMIN_PASSWORD"

dotnet run --project ExamOps.csproj -- --init-admin
```

也可以复制 [`appsettings.example.json`](appsettings.example.json) 为本地 `appsettings.json` 后修改；该文件已被 `.gitignore` 排除。正式环境禁止使用 `postgres` 超级用户、空密码或占位密码启动。

### 5. 启动并登录

```powershell
dotnet run --project ExamOps.csproj
```

默认监听 **`0.0.0.0:5080`**。本机访问 <http://localhost:5080>，局域网访问 `http://<服务器IP>:5080`，使用 `admin` 与刚设置的密码登录。

仅监听本机或修改端口：

```powershell
dotnet run --no-launch-profile --project ExamOps.csproj --urls http://127.0.0.1:8080
```

## 安全与审计

| 控制点 | 实现方式 |
| :--- | :--- |
| 身份与权限 | Cookie 认证、37 项细粒度权限、9 个系统角色、部门数据范围 |
| 会话撤销 | `UserSessionRegistry` 广播与数据库状态探针协同，旧 Circuit 与 Cookie 一并失效 |
| 数据库权限 | `examops_app` 最小权限；审计、答卷事件、调分与成绩快照禁止更新/删除 |
| 文件与导入 | 校验扩展名、OOXML/ZIP 结构、XML 与解压上限，拒绝宏、公式和外部链接 |
| 文件隔离 | GUID 命名、`Data/` 存储、相对路径入库、鉴权下载与 `nosniff` |
| 请求防护 | 默认认证策略、防伪令牌、登录/导入限流、HSTS 与 Secure Cookie |
| 业务留痕 | 写操作记录操作者、动作、实体与结果；成绩发布内容带 SHA-256 校验 |

发现安全问题请使用 [GitHub 私密漏洞报告](https://github.com/tmy2623231/ExamOps/security/advisories/new)。不要在公开 Issue 中提交凭据、连接串、个人数据或尚未修复的漏洞细节。

## 验证

### Release 构建与离线自检

以下自检不会连接数据库，但依赖注入阶段仍要求格式合法的连接串。

```powershell
dotnet restore ExamOps.sln
dotnet build ExamOps.sln --configuration Release --no-restore

$env:EXAMOPS_DB_CONNECTION = "Host=127.0.0.1;Port=5432;Database=examops_check;Username=examops_check;Password=offline-check-only;SSL Mode=Disable"

dotnet run --no-build --configuration Release --project ExamOps.csproj -- --self-check
dotnet run --no-build --configuration Release --project ExamOps.csproj -- --import-parser-check
```

<details>
<summary><strong>数据库与业务事务自检</strong></summary>

以下命令需要连接已初始化的数据库；Phase 1–5 使用事务回滚，不保留测试业务数据。

```powershell
psql -h 127.0.0.1 -U postgres -d examops_db -v ON_ERROR_STOP=1 -f sql/smoke_test.sql

dotnet run --no-build --configuration Release --project ExamOps.csproj -- --phase1-check
dotnet run --no-build --configuration Release --project ExamOps.csproj -- --phase2-check
dotnet run --no-build --configuration Release --project ExamOps.csproj -- --phase3-check
dotnet run --no-build --configuration Release --project ExamOps.csproj -- --phase4-check
dotnet run --no-build --configuration Release --project ExamOps.csproj -- --phase4-concurrency-check
dotnet run --no-build --configuration Release --project ExamOps.csproj -- --phase5-check
```

</details>

GitHub Actions 在 `main` 推送与 Pull Request 时执行 Release 构建、算法自检与 XLSX 解析自检。

## 参与贡献

提交变更前请先搜索已有 [Issues](https://github.com/tmy2623231/ExamOps/issues)；较大的功能或结构调整建议先讨论。提交 Pull Request 时请说明变更目的、验证命令、数据库影响与回滚方式。

更多本地约定见 [CONTRIBUTING.md](CONTRIBUTING.md)，安全问题请参阅 [SECURITY.md](SECURITY.md)。不要提交真实密钥、个人数据、业务导出文件或 `Data/` 内容；数据库结构变更需同步更新 `sql/schema.sql` 与 `sql/smoke_test.sql`。

## 设计与动效致谢

界面采用 Swiss Minimalism 理性设计体系，支持浅色/深色主题、移动端适配和 `prefers-reduced-motion` 无障碍降级。昼夜天空开关、`Ctrl+K` 命令面板、堆叠通知、滚动数字、动态图表与四步向导进度条参考了 [Lucian UX/UI Prompt](https://lucianlabs.dev/uxui-prompt)（MIT License），对应组件保留许可证声明。
