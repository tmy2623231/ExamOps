# ExamOps Docker 部署与持久化升级指南

本文档说明如何使用 Docker Compose 一键部署 **ExamOps（.NET 10 LTS + PostgreSQL 17）**，以及生产环境中必须落实的**数据持久化、配置防丢、零丢失升级、备份恢复、全网卡 `0.0.0.0:端口` 监听与反向代理配置**。

---

## 一、一键拉起（开箱即用，无需 `.env`）

### 1. 克隆并直接启动

```bash
git clone https://github.com/tmy2623231/ExamOps.git && cd ExamOps
docker compose up -d --build
```

无需创建 `.env`，开箱即用的默认账号如下：

| 账号 | 用途 | 默认密码 |
| :--- | :--- | :--- |
| `admin` | 应用管理员（Web 登录） | `P@ssw0rd` |
| `postgres` | 数据库超级用户（仅供初始化与运维使用） | `P@ssw0rd` |
| `examops_app` | 应用最小权限角色（业务运行时专用） | `P@ssw0rd` |

> [!WARNING]
> 默认密码仅供快速体验与内网验证。生产/公网部署务必复制 `.env.example` 为 `.env` 并替换全部默认密码（见下方「可选：自定义 `.env`」），切勿以默认口令对公网开放。

### 2. 启动编排服务

```bash
docker compose up -d --build
```

编排包含三个服务，按健康依赖顺序自动完成：
1. `postgres`（`postgres:17-alpine`）：启动持久化 PostgreSQL 17 实例；
2. `db-init`：等待数据库健康后，同步最小权限角色 `examops_app` 口令，按需幂等执行 `sql/schema.sql` → `sql/seed.sql` → `sql/security.sql`；
   - 其中"等待数据库就绪"由 `EXAMOPS_DB_WAIT_SECONDS` 控制最长等待（默认 60 秒，必须为正整数，超时以退出码 1 放弃初始化）；
3. `examops`（非 root 用户 `app`，UID `1654`）：仅当 `admin` 尚无密码哈希时执行 `--init-admin-if-empty`，然后启动 Web 服务。

### 3. 验证就绪与访问

```bash
docker compose ps
curl -fsS http://127.0.0.1:${EXAMOPS_PORT:-5080}/health/ready
```

预期返回：`{"status":"ok","db":true,"writable":true}`。

- 本机访问：`http://localhost:5080`
- 局域网/手机扫码：`http://<服务器局域网IP>:5080`（默认映射 `0.0.0.0:${EXAMOPS_PORT:-5080}:5080`）
- 使用默认账号 `admin / P@ssw0rd` 登录（若已通过 `.env` 自定义 `EXAMOPS_ADMIN_PASSWORD`，则以自定义密码为准）。

### 可选：自定义 `.env`

```bash
cp .env.example .env
```

编辑 `.env` 替换默认密码（8-128 位字符）：

```env
EXAMOPS_PORT=5080
# 建议填局域网可访问地址（如 http://192.168.1.100:5080）或反代域名，供手机扫码直达开考
EXAMOPS_PUBLIC_URL=http://192.168.1.100:5080

POSTGRES_DB=examops_db
POSTGRES_USER=postgres
POSTGRES_PASSWORD=P@ssw0rd
# EXAMOPS_APP_DB_PASSWORD 切勿包含分号 ; 或双引号 "（会破坏 Npgsql 连接串解析）
EXAMOPS_APP_DB_PASSWORD=P@ssw0rd
# EXAMOPS_ADMIN_PASSWORD 为 8-128 位密码，未设置时默认 P@ssw0rd
EXAMOPS_ADMIN_PASSWORD=P@ssw0rd

# 可选：Outbox 群通知（企微 / 钉钉 / 飞书）。留空即零开销 No-Op，仅推送高价值事件脱敏摘要
# EXAMOPS_WEBHOOK_URL=https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=<机器人密钥>
# EXAMOPS_WEBHOOK_FORMAT=auto
# 可选：auto（按域名识别）/ wecom / dingtalk / feishu / generic
```

> [!WARNING]
> 启动脚本会拒绝任何空密码或包含 `CHANGE_ME`、`REPLACE_WITH`、`<` 等占位符的口令。`.env` 已被 `.gitignore` 与 `.dockerignore` 排除，切勿提交到代码仓库。

> [!CAUTION]
> `EXAMOPS_WEBHOOK_URL` 中常含群机器人的 `key` / `access_token`，属于凭据：只在 `.env` 或宿主环境注入，切勿写进 `docker-compose.yml`、镜像或任何入库文件；应用日志、控制台与 Outbox 的 `last_error` 均不会记录该地址。

> [!TIP]
> 若需在启动后补设自定义管理员密码，可执行 `docker compose run --rm -e EXAMOPS_ADMIN_PASSWORD='<8-128位密码>' examops --init-admin-if-empty` 补救（无需再写 `dotnet examops.dll` 前缀，容器入口脚本会自动透传参数）。

---

## 二、持久化需求清单（升级不丢数据/配置）

> [!CAUTION]
> **切勿在生产环境执行 `docker compose down -v`！** `-v` 参数会删除命名卷 `examops_pgdata` 与 `examops_data`，导致全部数据库记录、题库附件、导出件、日志与加密密钥永久丢失。

ExamOps 的全部运行时状态集中在以下 4 类持久化资产中，重建容器或升级镜像时必须保留：

| 资产类型 | 容器路径 / 载体 | 默认卷名 / 宿主机位置 | 核心作用 | 若未持久化/丢失的后果 |
| :--- | :--- | :--- | :--- | :--- |
| **PostgreSQL 数据目录** | `/var/lib/postgresql/data` | 命名卷 `examops_pgdata` | 全部组织、用户、题库、试卷、考试任务、答卷、成绩快照与审计记录 | **全库数据清空**，历史考试与审计记录不可恢复 |
| **DataProtection 密钥环** | `/app/Data/keys` | 命名卷 `examops_data` | ASP.NET Core 认证 Cookie 与防伪令牌（Antiforgery）加密主密钥（`.xml`） | 每次容器重建/升级后**所有已登录用户（「30 天免登录」Cookie）集体失效被踢下线**，未提交表单触发防伪校验异常 |
| **上传/导出/日志/备份文件** | `/app/Data/{uploads,export,logs,tmp,backup}` | 命名卷 `examops_data` | `uploads/`：题库导入 `.xlsx` 原始附件；`export/`：报表导出件；`logs/`：运行/错误/审计日志；`backup/`：备份文件；`tmp/`：原子写中转 | 导入批次原文件丢失（`OpenImportAsync` 报找不到文件）、历史导出下载 404、审计文本日志丢失 |
| **环境密钥与外挂配置** | 宿主机 `.env` + 可选只读文件 `/app/config/appsettings.Production.json` | 宿主机仓库同级 `.env`（可单独离线保管） | 库密码、端口、反代信任网段、保留天数、`EXAMOPS_PUBLIC_URL` 等运行参数 | 重建时若覆盖或改动 `POSTGRES_PASSWORD`/`EXAMOPS_APP_DB_PASSWORD` 会导致鉴权失败或端口漂移 |

### 持久化方式选择

#### 方式 A：Docker 命名卷（默认，开箱即用）
`docker-compose.yml` 已默认声明顶级命名卷 `examops_pgdata` 与 `examops_data`。普通 `docker compose up -d --build` 或 `docker compose down && docker compose up -d` 均不会删除命名卷。

#### 方式 B：宿主机目录 Bind Mount（便于直接查看/备份文件）
若希望将文件直接落到宿主机固定目录（如 `/srv/examops`），可创建 `docker-compose.override.yml`（或修改挂载卷）并在**首次启动前授权非 root 运行用户 `UID 1654`**：

```bash
sudo mkdir -p /srv/examops/pgdata /srv/examops/data /srv/examops/config
# ExamOps 镜像以内置非 root 用户 app (UID/GID 1654) 运行，必须赋予宿主机 data 目录写权限
sudo chown -R 1654:1654 /srv/examops/data
```

若使用只读外挂配置 `appsettings.Production.json`：
1. 参考 `appsettings.example.json` 在宿主机编写 `appsettings.Production.json`；
2. 在 `docker-compose.yml` 中取消注释 `./appsettings.Production.json:/app/config/appsettings.Production.json:ro`；
3. 在 `.env` 中设置 `EXAMOPS_CONFIG_FILE=/app/config/appsettings.Production.json`。

---

## 三、零丢失升级标准流程

镜像升级与代码更新时，ExamOps 通过以下三重保护机制确保**不丢数据、不丢失配置、不覆盖已有账号密码**：
1. **密码保护（`--init-admin-if-empty`）**：容器入口检测到 `admin` 已有 `password_hash` 时直接跳过初始化，您在后台修改后的管理员新密码不会被 `.env` 中的旧初始密码覆盖；
2. **数据保护（版本感知 `init-db.sh`）**：`db-init` 检测到 `schema_meta.schema_version` 已等于目标版本（且未开启 `EXAMOPS_FORCE_DB_SYNC=true`）时，仅重跑幂等 `sql/security.sql` 校验权限，**完整保留所有业务数据、自建部门树与账号**；
3. **会话连续（`Data/keys` 持久化）**：DataProtection 密钥环落在持久化卷 `/app/Data/keys`，升级重建容器后旧版在有效期内已登录用户的 Cookie 依然有效。

> [!CAUTION]
> `EXAMOPS_FORCE_DB_SYNC=true` 会重跑 `seed.sql` 并将 10 个系统角色的权限授权重置为出厂默认配置，操作前必须先执行第四节备份。

### 标准升级步骤

```bash
# 1. 升级前务必同批备份数据库与 Data 目录（见第四节）

# 2. 拉取最新代码或切换新版本镜像
git pull --ff-only

# 3. 检查 .env.example 是否有新增配置项（保留现有 .env 中的真实密码）
diff -u .env.example .env || true

# 4. 仅重建并滚动替换容器（严禁加 -v！）
docker compose up -d --build

# 5. 查看初始化与启动日志、验证健康检查
docker compose logs --tail=50 db-init examops
curl -fsS http://127.0.0.1:${EXAMOPS_PORT:-5080}/health/ready
```

> [!NOTE]
> 若新版本升级涉及 `schema_meta.schema_version` 变更（如未来升级到 `1.2.0`），请先完成**第四节同批备份**，再拉取代码执行 `docker compose up -d --build`，`db-init` 会按版本差异执行幂等增量 DDL（`CREATE TABLE IF NOT EXISTS` / `ADD COLUMN IF NOT EXISTS`）。

---

## 四、备份与恢复演练（PostgreSQL 与 `Data/` 同批次）

数据库内的 `import_batch.file_key` 与磁盘 `Data/uploads` 强绑定，**必须同批次备份数据库与 `examops_data` 卷**。

### 1. 在线热备份（可照抄）

```bash
BACKUP_DIR="./backups/$(date +%Y-%m-%d_%H%M%S)"
mkdir -p "$BACKUP_DIR"

# 1) 备份 PostgreSQL（自定义压缩归档 -Fc，支持跨版本/新库干净恢复；在 postgres 容器内展开环境变量）
docker compose exec -T postgres sh -c 'pg_dump -U "$POSTGRES_USER" -Fc "$POSTGRES_DB"' > "$BACKUP_DIR/examops_db.dump"

# 2) 备份持久化 Data 卷（uploads / keys / logs / export）
docker run --rm \
  -v examops_examops_data:/source:ro \
  -v "$(pwd)/$BACKUP_DIR:/backup" \
  alpine:3.20 tar czf /backup/examops_data.tar.gz -C /source .

# 3) 记录当前环境配置（建议加密保管）
cp .env "$BACKUP_DIR/.env.bak"
```

> [!TIP]
> 命名卷实际全名可通过 `docker volume ls | grep examops` 确认（Compose 默认前缀为目录名，如 `examops_examops_data` 与 `examops_examops_pgdata`）。

### 2. 异机 / 空库恢复演练

```bash
# 1) 停止应用容器，防止写入冲突
docker compose stop examops

# 2) 还原 Data 卷（含 DataProtection 密钥与上传附件）
docker compose up -d postgres
docker run --rm \
  -v examops_examops_data:/target \
  -v "$(pwd)/$BACKUP_DIR:/backup:ro" \
  alpine:3.20 sh -c "rm -rf /target/* && tar xzf /backup/examops_data.tar.gz -C /target && chown -R 1654:1654 /target"

# 3) 还原 PostgreSQL（在 postgres 容器内展开环境变量，确保 examops_app 角色已存在）
docker compose exec -T postgres sh -c 'psql -U "$POSTGRES_USER" -d postgres -v ON_ERROR_STOP=1 -c "DROP DATABASE IF EXISTS \"$POSTGRES_DB\";" && createdb -U "$POSTGRES_USER" "$POSTGRES_DB"'
docker compose exec -T postgres sh -c 'pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --no-owner --no-privileges' < "$BACKUP_DIR/examops_db.dump"

# 4) 重新执行 db-init（同步角色口令与权限）并拉起应用
docker compose up -d
curl -fsS http://127.0.0.1:${EXAMOPS_PORT:-5080}/health/ready
```

### 3. 定时自动备份与轮转（脚本方式，无备份 sidecar 容器）

仓库提供 `scripts/backup-pg.ps1`（Windows PowerShell 5.1）与 `scripts/backup-pg.sh`（POSIX/bash）。两者使用 `pg_dump -Fc -Z 6` 生成自定义压缩归档，先写 `.tmp`、校验非空后原子重命名为 `.dump`，并按 `RetentionDays`（默认 14）与 `MaxBackups`（默认 30）轮转，保底保留最近 `MaxBackups` 份。**认证仅通过 `PGPASSWORD` 环境变量或 `~/.pgpass` 提供，脚本不保存真实口令或内网地址。** 方案不包含后台备份 sidecar 容器，由宿主机调度器触发。

- **Windows 任务计划程序**：新建基本任务，操作选择 `powershell.exe`，参数：
  ```powershell
  -NoProfile -ExecutionPolicy Bypass -File "C:\srv\ExamOps\scripts\backup-pg.ps1" -BackupDir "C:\srv\ExamOps\Data\backup" -PgHost 127.0.0.1 -Port 5432 -Database examops_db -Username postgres
  ```
  任务运行账户需能读取 `PGPASSWORD`（建议机器级环境变量或受控凭据），无需把口令写进任务参数；`pg_dump` 需使用具备表与序列读取权限的角色（如 `postgres` 或专用只读备份角色，最小权限应用角色 `examops_app` 无权导出序列）。
- **Linux cron**：`crontab -e` 添加每日 02:00 执行：
  ```cron
  0 2 * * * PGPASSWORD="$(cat /etc/examops/pgpass)" /usr/bin/env bash /srv/ExamOps/scripts/backup-pg.sh >> /srv/ExamOps/Data/logs/backup-cron.log 2>&1
  ```
- **systemd timer**：`examops-backup.service` 中 `ExecStart=/srv/ExamOps/scripts/backup-pg.sh`，配套 `examops-backup.timer` 设置 `OnCalendar=*-*-* 02:00:00` 与 `Persistent=true`，`systemctl enable --now examops-backup.timer`。
- **隔离容器（如临时 5434 库）**：设置 `-ContainerName examops-pg-temp`（Windows）或 `EXAMOPS_PG_CONTAINER=examops-pg-temp`（bash），脚本改用 `docker exec pg_dump` + `docker cp` 取回归档，避免宿主机未安装 `pg_dump`。

恢复演练（用生成的 `.dump` 做一次空库还原，确认备份有效）：

```bash
# 在 postgres 容器内还原到临时库 examops_restore_test
docker compose exec -T postgres sh -c 'createdb -U "$POSTGRES_USER" examops_restore_test'
docker compose exec -T postgres sh -c 'pg_restore -U "$POSTGRES_USER" -d examops_restore_test --no-owner --no-privileges' < Data/backup/<时间戳>.dump
# 校验关键表与 schema 版本
docker compose exec -T postgres psql -U "$POSTGRES_USER" -d examops_restore_test -c "select schema_version from schema_meta;"
# 演练后清理临时库
docker compose exec -T postgres sh -c 'dropdb -U "$POSTGRES_USER" examops_restore_test'
```

---

## 五、`0.0.0.0:端口` 监听、手机扫码与 Nginx 反向代理

### 1. 修改对外端口（始终保持 `0.0.0.0` 全网卡可达）
在 `.env` 中修改 `EXAMOPS_PORT`（例如改为 `8080`）：

```env
EXAMOPS_PORT=8080
EXAMOPS_PUBLIC_URL=http://192.168.1.100:8080
```

重新执行 `docker compose up -d` 即可将端口映射切换为 `0.0.0.0:8080->5080`。确保服务器防火墙/安全组已放行对应端口。

> [!NOTE]
> 若挂载外部 `EXAMOPS_CONFIG_FILE` 且在 JSON 中显式写入了 `"Urls"`，其优先级高于 `EXAMOPS_PORT`；如需让 `EXAMOPS_PORT` 生效，请从外挂配置中移除 `"Urls"` 键（`appsettings.example.json` 已不再提供该键）。

### 2. 局域网分享二维码基准地址
在「分享考试入口」弹窗生成二维码时，若管理员从 `http://localhost:5080` 打开页面，未配置基准地址时二维码会包含 `localhost` 导致手机扫码打不开。在 `.env` 配置：

```env
EXAMOPS_PUBLIC_URL=http://192.168.1.100:5080
```
（或反向代理域名 `https://exam.yourcompany.com`），系统会自动将二维码与复制链接固定为该可路由地址。

### 3. Nginx HTTPS + Blazor SignalR（WebSocket）反向代理示例

Blazor Interactive Server 依赖 `/_blazor` WebSocket 长连接，且 Cookie `SameSite=Lax` / `SecurePolicy=SameAsRequest` 需要正确的 `X-Forwarded-Proto`：

1. 在 `.env` 中配置受信任代理网段（**切勿对公网直接开放未校验的透传**）：
   ```env
   EXAMOPS_PUBLIC_URL=https://exam.yourcompany.com
   EXAMOPS_TRUST_PROXY_NETWORKS=172.16.0.0/12,10.0.0.0/8,192.168.0.0/16,127.0.0.1
   ```
2. Nginx `server` 配置示例：
   ```nginx
   server {
       listen 443 ssl http2;
       server_name exam.yourcompany.com;

       client_max_body_size 12m;

       location / {
           proxy_pass http://127.0.0.1:5080;
           proxy_http_version 1.1;
           proxy_set_header Host $host;
           proxy_set_header X-Real-IP $remote_addr;
           proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
           proxy_set_header X-Forwarded-Proto $scheme;

           # Blazor Interactive Server WebSocket 必需头部
           proxy_set_header Upgrade $http_upgrade;
           proxy_set_header Connection "upgrade";
           proxy_read_timeout 3600s;
       }
   }
   ```
