#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
SERVER="${1:-${SERVER:-deploy@sshch.online}}"

rm -rf out
dotnet publish -c Release -o out
ssh "$SERVER" "rm -rf /tmp/aichat-new && mkdir -p /tmp/aichat-new"
rsync -az --delete out/ "$SERVER:/tmp/aichat-new/"
ssh -t "$SERVER" "sudo /usr/local/bin/aichat-deploy.sh"
