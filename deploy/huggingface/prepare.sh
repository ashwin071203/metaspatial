#!/usr/bin/env sh
# Assembles the Hugging Face Space contents from ml/ into a target folder (a clone of the Space repository).
#   sh deploy/huggingface/prepare.sh <path-to-space-clone>
set -eu
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../.." && pwd)
dest=${1:?usage: prepare.sh <path-to-space-clone>}
[ -d "$dest/.git" ] || { echo "$dest is not a git clone of the Space" >&2; exit 1; }
rm -rf "$dest/app"
cp -R "$repo/ml/app" "$dest/app"
find "$dest/app" -name '__pycache__' -type d -prune -exec rm -rf {} +
cp "$repo/ml/requirements.txt" "$repo/ml/requirements.lock" "$dest/"
cp "$here/Dockerfile" "$here/README.md" "$dest/"
echo "Space contents ready in $dest"
