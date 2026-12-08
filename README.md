<div align="center">

<img src="wwwroot/favicon.svg" width="72" height="72" alt="ExamOps" />

# ExamOps

**把发考、作答、复核和成绩公布，收进一条可审计的流程 —— 面向企业内网与培训考核的客观题考试平台**

<p>
  <img src="https://img.shields.io/badge/.NET-10.0%20LTS-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10.0 LTS" />
  <img src="https://img.shields.io/badge/Blazor-Interactive%20Server-2563EB?style=flat-square&logo=blazor&logoColor=white" alt="Blazor Interactive Server" />
  <img src="https://img.shields.io/badge/EF%20Core-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt="EF Core 10" />
  <img src="https://img.shields.io/badge/PostgreSQL-17-4169E1?style=flat-square&logo=postgresql&logoColor=white" alt="PostgreSQL 17" />
  <img src="https://img.shields.io/badge/SQL--First-Schema%201.1.0-0F766E?style=flat-square" alt="SQL-first Schema 1.1.0" />
  <img src="https://github.com/tmy2623231/ExamOps/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI" />
</p>

[快速开始](#快速开始) · [核心能力](#核心能力) · [验证与安全](#验证与安全)

</div>

## 界面预览

| 登录页（考场免登录提示） | 运营看板 · 浅色主题 |
| :---: | :---: |
| <img src="wwwroot/img/screenshots/login.png" alt="登录页" width="100%" /> | <img src="wwwroot/img/screenshots/dashboard-light.png" alt="运营看板浅色" width="100%" /> |

| 运营看板 · 深色主题 | 移动端（375px 零溢出） |
| :---: | :---: |
| <img src="wwwroot/img/screenshots/dashboard-dark.png" alt="运营看板深色" width="100%" /> | <img src="wwwroot/img/screenshots/mobile-375.png" alt="移动端 375px" width="240" /> |

浅色暖白侧栏与深色碳素墨黑侧栏随昼夜主题联动，全站高对比「饱和黄 · 碳素墨黑 · 荧光橙」配色；375px 视口严格零横向溢出，底部 Tab 导航直达核心页面。

## 核心能力

四类角色按 `sql/seed.sql` 真实权限划分，权限粒度 37 项、数据范围按部门子树收敛：

- **平台管理员 / 题库管理员**（`PlatformAdmin` / `QuestionManager`）：题库建库、单选/多选/判断题维护、发布版本与 XLSX 批量导题；平台管理员持全部权限。
- **部门 / 考务管理员**（`DeptAdmin` / `ExamManager`）：基于已发布试卷发布考试任务、按部门下发安排、跟踪监考进度、复核调分与公布成绩（限部门子树）。
- **领导 / 审计员**（`Leader` / `Auditor`）：全局统计报表与审计日志只读（`report.read` / `audit.read` + 导出）。
- **考生**（`Candidate`）：扫码免登录进入我的考试、在线作答、查分（`Self` 范围，仅本人数据）。

**流程闭环**：建库导题 → 组卷发布 → 发考下发 → 扫码作答 → 复核调分 → 公布查询。全程写操作审计留痕，成绩发布带 SHA-256 快照，未发布前分数保密。

## 快速开始

### 方式一：Docker Compose 一键部署（推荐）

```bash
git clone https://github.com/tmy2623231/ExamOps.git && cd ExamOps
cp .env.example .env && nano .env   # 替换全部 CHANGE_ME 占位密码
docker compose up -d --build        # 默认监听 0.0.0.0:5080
```

自动完成 `schema → seed → security` 初始化、管理员创建与数据持久化；备份恢复、升级防丢与反代配置详见 [DOCKER.md](DOCKER.md)。

### 方式二：本机 .NET 10 SDK + PostgreSQL 17

```powershell
createdb -h 127.0.0.1 -U postgres examops_db
psql -h 127.0.0.1 -U postgres -d examops_db -c "CREATE ROLE examops_app LOGIN PASSWORD '强密码';"
psql -h 127.0.0.1 -U postgres -d examops_db -v ON_ERROR_STOP=1 -f sql/schema.sql
psql -h 127.0.0.1 -U postgres -d examops_db -v ON_ERROR_STOP=1 -f sql/seed.sql
psql -h 127.0.0.1 -U postgres -d examops_db -v ON_ERROR_STOP=1 -f sql/security.sql

$env:EXAMOPS_DB_CONNECTION = "Host=127.0.0.1;Port=5432;Database=examops_db;Username=examops_app;Password=强密码;SSL Mode=Disable"
$env:EXAMOPS_ADMIN_PASSWORD = "12到128位管理员密码"
dotnet run --project ExamOps.csproj -- --init-admin
dotnet run --project ExamOps.csproj   # 默认监听 0.0.0.0:5080
```

## 验证与安全

```powershell
dotnet build ExamOps.sln --configuration Release --nologo          # 0 警告 0 错误
dotnet run --project ExamOps.csproj -- --self-check                # 离线算法与注入自检
dotnet run --project ExamOps.csproj -- --import-parser-check       # XLSX 解析自检
psql -d examops_db -f sql/smoke_test.sql                           # 数据库冒烟断言
dotnet run --project ExamOps.csproj -- --phase1-check              # 组织与权限（另有 phase2~5-check）
```

| 安全控制点 | 说明 |
| :--- | :--- |
| 身份与权限 | Cookie 认证、37 项细粒度权限、10 个系统角色、部门数据范围、会话主动撤销 |
| 数据库最小权限 | `examops_app` 只授必要增删改查；审计、答卷事件与成绩快照仅追加，禁止更新/删除 |
| 文件与导入 | GUID 命名隔离存储、扩展名与魔数双重校验、拒绝宏与公式、鉴权下载 + `nosniff` |
| 请求防护 | 防伪令牌、登录/导入限流、HSTS 与 Secure Cookie、防 XSS 白名单渲染 |

安全漏洞请通过 [GitHub 私密漏洞报告](https://github.com/tmy2623231/ExamOps/security/advisories/new) 提交，勿在公开 Issue 附凭据或未修复细节；本地约定见 [CONTRIBUTING.md](CONTRIBUTING.md) 与 [SECURITY.md](SECURITY.md)。

## 许可证与致谢

本项目采用 [MIT License](LICENSE)。界面参考 [Lucian UX/UI Prompt](https://lucianlabs.dev/uxui-prompt)（MIT License）实现昼夜主题开关、侧栏导航与动效细节，对应组件保留许可证声明。
