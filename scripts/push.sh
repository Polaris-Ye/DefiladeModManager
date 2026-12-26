#!/usr/bin/env bash
# 一键提交并推送到 GitHub（Polaris-Ye/DefiladeModManager）。
# 用法：
#   bash scripts/push.sh                # 提交所有改动并推送 main
#   bash scripts/push.sh "提交说明"     # 用自定义提交说明
#
# 前置：Windows 凭据管理器里已有可用的 GitHub 凭据（用户名 Polaris-Ye）。
#   若提示 403，请确认凭据对应的 token 对 DefiladeModManager 有 Contents:write 权限。
set -euo pipefail

cd "$(dirname "$0")/.."

if ! git rev-parse --is-inside-work-tree >/dev/null 2>&1; then
  echo "错误：当前目录不是 git 仓库（缺少 .git）" >&2
  exit 1
fi

if [ -n "$(git status --porcelain)" ]; then
  # 提交说明默认只写改动范围，不写内部过程/记录
  msg="${1:-更新代码 $(date '+%Y-%m-%d')}"
  git add -A
  git commit -q -m "$msg"
  echo "已提交：$msg"
else
  echo "工作区干净，无需提交。"
fi

branch="$(git rev-parse --abbrev-ref HEAD)"
echo "推送到 origin/$branch ..."
GIT_TERMINAL_PROMPT=0 git push origin "$branch"
echo "完成：https://github.com/Polaris-Ye/DefiladeModManager"
