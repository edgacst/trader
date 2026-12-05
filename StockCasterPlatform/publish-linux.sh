#!/usr/bin/env bash
set -euo pipefail

# Creates a self-contained Ubuntu x86_64 deployment bundle.
# Run setup-media-server.sh once before publishing so the Linux MediaMTX
# binary is copied into the output bundle.

script_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
project_file="${script_root}/StockCasterPlatform/StockCasterPlatform.csproj"
output_directory="${script_root}/artifacts/stockcaster-linux-x64"
media_binary="${script_root}/StockCasterPlatform/MediaServer/mediamtx"

if [[ ! -x "${media_binary}" ]]; then
  echo "Linux MediaMTX가 없습니다. 먼저 bash setup-media-server.sh 를 실행하세요." >&2
  exit 1
fi

rm -rf -- "${output_directory}"
dotnet publish "${project_file}" \
  --configuration Release \
  --runtime linux-x64 \
  --self-contained true \
  --output "${output_directory}"

echo "Ubuntu 배포 번들이 생성되었습니다: ${output_directory}"
