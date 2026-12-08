#!/bin/sh
set -eu

if [ "$#" -gt 0 ]; then
    exec dotnet examops.dll "$@"
fi

if [ -n "${EXAMOPS_ADMIN_PASSWORD:-}" ]; then
    case "$EXAMOPS_ADMIN_PASSWORD" in
        *CHANGE_ME*|*\<*|*REPLACE_WITH*|*数据库密码*)
            echo "[ExamOps] 错误：EXAMOPS_ADMIN_PASSWORD 仍为占位符，请在 .env 中设置 12-128 位强密码。" >&2
            exit 1
            ;;
    esac
    dotnet examops.dll --init-admin-if-empty
fi

exec dotnet examops.dll
