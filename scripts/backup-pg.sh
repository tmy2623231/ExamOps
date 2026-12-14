#!/usr/bin/env bash
# ExamOps PostgreSQL 逻辑备份（pg_dump -Fc -Z 6）+ 轮转清理。
# 认证仅通过 PGPASSWORD 环境变量或 ~/.pgpass 提供，脚本不含任何真实口令或内网地址。
# ContainerName 非空时改用 docker exec 在容器内生成，再 docker cp 取回（适配隔离容器）。
set -euo pipefail

BACKUP_DIR="${EXAMOPS_BACKUP_DIR:-Data/backup}"
PGHOST="${PGHOST:-127.0.0.1}"
PGPORT="${PGPORT:-5432}"
PGDATABASE="${PGDATABASE:-examops_db}"
PGUSER="${PGUSER:-examops_app}"
RETENTION_DAYS="${EXAMOPS_RETENTION_DAYS:-14}"
MAX_BACKUPS="${EXAMOPS_MAX_BACKUPS:-30}"
CONTAINER_NAME="${EXAMOPS_PG_CONTAINER:-}"

if [[ "$RETENTION_DAYS" -lt 1 || "$MAX_BACKUPS" -lt 1 ]]; then
  echo "RETENTION_DAYS 与 MAX_BACKUPS 必须 >= 1" >&2
  exit 2
fi

mkdir -p "$BACKUP_DIR"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
TMP_FILE="$BACKUP_DIR/$STAMP.tmp"
DEST_FILE="$BACKUP_DIR/$STAMP.dump"
cleanup_tmp() { [[ -f "$TMP_FILE" ]] && rm -f "$TMP_FILE"; }
trap cleanup_tmp EXIT

dump_args=(-Fc -Z 6 --no-owner --no-privileges -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" "$PGDATABASE")

if [[ -n "$CONTAINER_NAME" ]]; then
  REMOTE="/tmp/examops-backup-$STAMP.dump"
  if [[ -n "${PGPASSWORD:-}" ]]; then
    docker exec -e PGPASSWORD "$CONTAINER_NAME" pg_dump "${dump_args[@]}" -f "$REMOTE"
  else
    docker exec "$CONTAINER_NAME" pg_dump "${dump_args[@]}" -f "$REMOTE"
  fi
  docker cp "$CONTAINER_NAME:$REMOTE" "$TMP_FILE"
  docker exec "$CONTAINER_NAME" rm -f "$REMOTE" >/dev/null
else
  pg_dump "${dump_args[@]}" -f "$TMP_FILE"
fi

if [[ ! -s "$TMP_FILE" ]]; then
  echo "临时备份文件为空，已丢弃" >&2
  exit 1
fi

mv -f "$TMP_FILE" "$DEST_FILE"
trap - EXIT
echo "备份完成：$DEST_FILE"

# 轮转：保留最近 MAX_BACKUPS 个；仅对超出 MAX_BACKUPS 且超过 RETENTION_DAYS 的 .dump 清理（保留期优先，双条件一致）。
mapfile -t BACKUPS < <(find "$BACKUP_DIR" -maxdepth 1 -type f -name '*.dump' -printf '%T@ %p\n' | sort -nr | sed 's/^[^ ]* //')
index=0
for file in "${BACKUPS[@]}"; do
  index=$((index + 1))
  if (( index <= MAX_BACKUPS )); then
    continue
  fi
  if [[ -n "$(find "$file" -mtime "+$RETENTION_DAYS" -print -quit)" ]]; then
    rm -f "$file"
    echo "已清理过期备份：$(basename "$file")"
  fi
done
