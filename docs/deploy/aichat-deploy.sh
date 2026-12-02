#!/usr/bin/env bash
# Серверная часть выкладки сервиса чатов. Положить в /usr/local/bin/aichat-deploy.sh (root:root, chmod 755);
# вызывается из publish-aichat.sh через sudo. Раскладка: /opt/cupboard-aichat/releases/<время>, ссылка current на рабочий релиз.
# Не получилось поднять сервис: возвращается прежний релиз.

set -euo pipefail

APP=/opt/cupboard-aichat
NEW=/tmp/cupboard-aichat-new
SERVICE=cupboard-aichat
READY_URL=http://127.0.0.1:5058/health/ready
KEEP=5

[ -d "$NEW" ] || { echo "Нет каталога $NEW: сначала скопируйте сборку"; exit 1; }

stamp=$(date +%Y%m%d%H%M%S)
mkdir -p "$APP/releases"
cp -a "$NEW" "$APP/releases/$stamp"
chown -R cupboard-aichat:cupboard-aichat "$APP/releases/$stamp"
previous=$(readlink -f "$APP/current" 2>/dev/null || true)

systemctl stop "$SERVICE" || true
ln -sfn "$APP/releases/$stamp" "$APP/current"
systemctl start "$SERVICE"

for _ in $(seq 1 30); do
    if curl -fsS --max-time 3 "$READY_URL" >/dev/null 2>&1; then
        echo "Сервис чатов запущен ($stamp)"
        # старые релизы удаляем, оставляя несколько последних для отката
        ls -1dt "$APP"/releases/*/ | tail -n +$((KEEP + 1)) | xargs -r rm -rf
        exit 0
    fi
    sleep 2
done

echo "Сервис не стал готовым за минуту: откат" >&2
systemctl stop "$SERVICE" || true
if [ -n "$previous" ] && [ -d "$previous" ]; then
    ln -sfn "$previous" "$APP/current"
    systemctl start "$SERVICE" || true
fi
journalctl -u "$SERVICE" -n 40 --no-pager || true
exit 1
