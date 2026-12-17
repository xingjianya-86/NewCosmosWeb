#!/usr/bin/env bash
# NewCosmos 容器自愈：等待 ZeroTier 地址就绪后，只拉起未运行的容器。
# 单一保护层：systemd timer 定时调用本脚本；不在 compose 里做跨项目依赖，也不加 cron。
set -u

MAINT_FLAG=/etc/newcosmos/maintenance
ZT_IP=10.110.0.2

log() { echo "[$(date '+%F %T')] $*"; }

if [ -e "$MAINT_FLAG" ]; then
    log "maintenance flag present ($MAINT_FLAG); skip"
    exit 0
fi

if ! ip -4 addr show | grep -qE "inet ${ZT_IP}/"; then
    log "ZeroTier IP ${ZT_IP} not present; skip"
    exit 0
fi

# 只修复“端口绑定竞态”导致的退出（ExitCode=255）。
# 手动 stop（0/143）、应用崩溃（1/139）、OOM（137）不自动拉起，避免掩盖真实问题。
# created/restarting/paused/missing 通常是发布或人工操作进行中，也跳过。
should_repair() {
    local name="$1" state exit_code
    state=$(docker inspect -f '{{.State.Status}}' "$name" 2>/dev/null || echo missing)
    if [ "$state" = "running" ]; then
        log "$name already running"
        return 1
    fi
    if [ "$state" != "exited" ]; then
        log "$name state=${state}; skip (deploy/manual operation in progress)"
        return 1
    fi

    exit_code=$(docker inspect -f '{{.State.ExitCode}}' "$name" 2>/dev/null || echo unknown)
    if [ "$exit_code" != "255" ]; then
        log "$name exited code=${exit_code}; skip (manual stop or app error)"
        return 1
    fi

    log "$name exited code=255 (port bind race); repairing"
    return 0
}

ensure_server() {
    local image tag
    if ! should_repair newcosmos-server; then
        return 0
    fi

    # 复用已部署镜像标签：deploy-server.ps1 通过 NC_IMAGE_TAG 指定版本，
    # 这里从现有容器读取，避免回退到 compose 的 local 默认标签。
    image=$(docker inspect -f '{{.Config.Image}}' newcosmos-server 2>/dev/null || true)
    tag=${image##*:}
    log "newcosmos-server starting (image=${image:-compose default})"
    if [ -n "$image" ] && [ "$tag" != "$image" ]; then
        (cd /srv/newcosmos/server && NC_IMAGE_TAG="$tag" docker compose up -d --no-deps server)
    else
        (cd /srv/newcosmos/server && docker compose up -d --no-deps server)
    fi
}

ensure_ocr() {
    if ! should_repair nc-ocr-api; then
        return 0
    fi

    log "nc-ocr-api starting"
    (cd /opt/newcosmos-ocr && docker compose up -d --no-recreate)
}

ensure_server
ensure_ocr

# 仅记录健康结果，不在同一次运行里反复重启，避免抖动循环。
sleep 5
# OCR 只发布在 10.110.0.2 / 192.168.0.2，不绑 127.0.0.1；Web API 两处都绑。
for url in http://127.0.0.1:8787/health http://10.110.0.2:8788/health; do
    if curl -fsS --max-time 5 "$url" >/dev/null 2>&1; then
        log "health OK: $url"
    else
        log "health FAIL: $url"
    fi
done
