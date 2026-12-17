#!/usr/bin/env bash
# 限制 Docker 发布的 PostgreSQL 5432：只允许宿主本地、LAN、ZeroTier、Docker 网桥。
# 其他 Docker 端口不受影响。Docker 重启后由 newcosmos-docker-firewall.service 重新应用。
set -euo pipefail

# Docker 启动后通常已创建 DOCKER-USER；开机瞬间若尚未就绪，短暂等待。
for _ in $(seq 1 15); do
    if iptables -S DOCKER-USER >/dev/null 2>&1; then
        break
    fi
    sleep 1
done
iptables -S DOCKER-USER >/dev/null 2>&1 || {
    echo "DOCKER-USER chain not ready" >&2
    exit 1
}

iptables -F DOCKER-USER
iptables -A DOCKER-USER -p tcp --dport 5432 -s 127.0.0.1 -j ACCEPT
iptables -A DOCKER-USER -p tcp --dport 5432 -s 192.168.0.0/16 -j ACCEPT
iptables -A DOCKER-USER -p tcp --dport 5432 -s 10.110.0.0/24 -j ACCEPT
iptables -A DOCKER-USER -p tcp --dport 5432 -s 172.16.0.0/12 -j ACCEPT
iptables -A DOCKER-USER -p tcp --dport 5432 -j DROP
iptables -A DOCKER-USER -j RETURN
