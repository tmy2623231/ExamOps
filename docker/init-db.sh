#!/bin/sh
set -eu

PGHOST="${PGHOST:-postgres}"
PGPORT="${PGPORT:-5432}"
PGUSER="${PGUSER:-postgres}"
PGDATABASE="${PGDATABASE:-examops_db}"
TARGET_SCHEMA_VERSION="${EXAMOPS_SCHEMA_VERSION:-1.1.0}"
FORCE_SYNC="${EXAMOPS_FORCE_DB_SYNC:-false}"

reject_placeholder() {
    name="$1"
    val="$2"
    if [ -z "$val" ]; then
        echo "[db-init] 错误：环境变量 $name 不能为空。" >&2
        exit 1
    fi
    case "$val" in
        *CHANGE_ME*|*\<*|*REPLACE_WITH*|*数据库密码*)
            echo "[db-init] 错误：环境变量 $name 仍为占位符，请在 .env 中替换为真实强密码。" >&2
            exit 1
            ;;
    esac
}

reject_placeholder "POSTGRES_PASSWORD" "${POSTGRES_PASSWORD:-}"
reject_placeholder "EXAMOPS_APP_DB_PASSWORD" "${EXAMOPS_APP_DB_PASSWORD:-}"

case "$EXAMOPS_APP_DB_PASSWORD" in
    *";"*|*'"'*)
        echo '[db-init] 错误：EXAMOPS_APP_DB_PASSWORD 不得包含分号 ; 或双引号 "（会破坏 Npgsql 连接串解析）。' >&2
        exit 1
        ;;
esac

export PGPASSWORD="$POSTGRES_PASSWORD"

DB_WAIT_SECONDS="${EXAMOPS_DB_WAIT_SECONDS:-60}"
case "$DB_WAIT_SECONDS" in
    ''|*[!0-9]*)
        echo "[db-init] 错误：EXAMOPS_DB_WAIT_SECONDS 必须为正整数（当前值 '$DB_WAIT_SECONDS'）。" >&2
        exit 1
        ;;
esac
if [ "$DB_WAIT_SECONDS" -le 0 ]; then
    echo "[db-init] 错误：EXAMOPS_DB_WAIT_SECONDS 必须为正整数（当前值 '$DB_WAIT_SECONDS'）。" >&2
    exit 1
fi

echo "[db-init] 等待 PostgreSQL ($PGHOST:$PGPORT) 就绪，最长 $DB_WAIT_SECONDS 秒..."
DB_WAITED=0
until pg_isready -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" >/dev/null 2>&1; do
    if [ "$DB_WAITED" -ge "$DB_WAIT_SECONDS" ]; then
        echo "[db-init] 错误：等待 PostgreSQL ($PGHOST:$PGPORT) 超过 $DB_WAIT_SECONDS 秒仍未就绪，已放弃初始化。" >&2
        exit 1
    fi
    sleep 1
    DB_WAITED=$((DB_WAITED + 1))
done

echo "[db-init] 同步最小权限应用角色 examops_app..."
psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d postgres -v ON_ERROR_STOP=1 \
    -v app_pass="$EXAMOPS_APP_DB_PASSWORD" <<'SQL'
SELECT set_config('examops.app_pass', :'app_pass', false);
DO $role_sync$
DECLARE
    v_pass text := current_setting('examops.app_pass');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'examops_app') THEN
        EXECUTE format('CREATE ROLE examops_app LOGIN PASSWORD %L', v_pass);
    ELSE
        EXECUTE format('ALTER ROLE examops_app WITH LOGIN PASSWORD %L', v_pass);
    END IF;
END $role_sync$;
SQL

DB_EXISTS="$(printf "SELECT 1 FROM pg_database WHERE datname = :'dbname';\n" \
    | psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d postgres -tA -v ON_ERROR_STOP=1 -v dbname="$PGDATABASE" \
    | tr -d '[:space:]')"
if [ "$DB_EXISTS" != "1" ]; then
    echo "[db-init] 创建数据库 $PGDATABASE..."
    createdb -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" "$PGDATABASE"
fi

CURRENT_VERSION="$(psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d "$PGDATABASE" -tAc \
    "SELECT CASE WHEN to_regclass('public.schema_meta') IS NULL THEN '' ELSE COALESCE((SELECT schema_version FROM schema_meta WHERE id = 1), '') END" | tr -d '[:space:]')"

if [ -z "$CURRENT_VERSION" ] || [ "$CURRENT_VERSION" != "$TARGET_SCHEMA_VERSION" ] || [ "$FORCE_SYNC" = "true" ]; then
    echo "[db-init] 检测到 schema 版本 '${CURRENT_VERSION:-未初始化}'，开始执行幂等 DDL/种子/权限脚本（目标 $TARGET_SCHEMA_VERSION）..."
    psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d "$PGDATABASE" -v ON_ERROR_STOP=1 -f /sql/schema.sql
    psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d "$PGDATABASE" -v ON_ERROR_STOP=1 -f /sql/seed.sql
    psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d "$PGDATABASE" -v ON_ERROR_STOP=1 -f /sql/security.sql
else
    echo "[db-init] 数据库已处于目标版本 $CURRENT_VERSION，保留存量业务数据并校验最小权限 ACL..."
    psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d "$PGDATABASE" -v ON_ERROR_STOP=1 -f /sql/security.sql
fi

echo "[db-init] 数据库初始化与权限校验完成。"
