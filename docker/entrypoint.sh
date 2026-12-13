#!/bin/sh
set -eu

if [ "$#" -gt 0 ]; then
    exec dotnet examops.dll "$@"
fi

EXAMOPS_ADMIN_PASSWORD="${EXAMOPS_ADMIN_PASSWORD:-P@ssw0rd}"
export EXAMOPS_ADMIN_PASSWORD

case "$EXAMOPS_ADMIN_PASSWORD" in
    *CHANGE_ME*|*\<*|*REPLACE_WITH*|*数据库密码*)
        echo "[ExamOps] 错误：EXAMOPS_ADMIN_PASSWORD 仍为占位符，请在 .env 中设置 8-128 位密码。" >&2
        exit 1
        ;;
esac
dotnet examops.dll --init-admin-if-empty

exec dotnet examops.dll
