#!/usr/bin/env bash
set -euo pipefail

# Installs the Linux x86_64 MediaMTX binary used by StockCaster Platform.
# Run this script from the StockCasterPlatform directory on Ubuntu 24.04+.

version="1.20.0"
archive_name="mediamtx_v${version}_linux_amd64.tar.gz"
download_url="https://github.com/bluenviron/mediamtx/releases/download/v${version}/${archive_name}"
expected_hash="952d5f7d31d1b448ab4da4509550594c511d42636db9d7bb175d377f4ede81df"
script_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
media_directory="${script_root}/StockCasterPlatform/MediaServer"
temporary_root="$(mktemp -d "${TMPDIR:-/tmp}/stockcaster-mediamtx.XXXXXX")"
archive_path="${temporary_root}/${archive_name}"
extract_path="${temporary_root}/extracted"

cleanup() {
  rm -rf -- "${temporary_root}"
}
trap cleanup EXIT

case "$(uname -m)" in
  x86_64|amd64) ;;
  *)
    echo "이 스크립트는 x86_64/amd64 Ubuntu 서버용입니다. 현재 아키텍처: $(uname -m)" >&2
    exit 1
    ;;
esac

if command -v curl >/dev/null 2>&1; then
  curl --fail --location --retry 3 --output "${archive_path}" "${download_url}"
elif command -v wget >/dev/null 2>&1; then
  wget --quiet --tries=3 --output-document="${archive_path}" "${download_url}"
else
  echo "curl 또는 wget이 필요합니다. sudo apt install -y curl 을 먼저 실행하세요." >&2
  exit 1
fi

actual_hash="$(sha256sum "${archive_path}" | awk '{print $1}')"
if [[ "${actual_hash}" != "${expected_hash}" ]]; then
  echo "MediaMTX 파일 검증에 실패했습니다." >&2
  echo "예상: ${expected_hash}" >&2
  echo "실제: ${actual_hash}" >&2
  exit 1
fi

mkdir -p -- "${extract_path}" "${media_directory}"
tar -xzf "${archive_path}" -C "${extract_path}"
if [[ ! -f "${extract_path}/mediamtx" ]]; then
  echo "압축 파일에서 mediamtx 실행 파일을 찾을 수 없습니다." >&2
  exit 1
fi

install -m 0755 "${extract_path}/mediamtx" "${media_directory}/mediamtx"
echo "MediaMTX v${version} Linux 설치가 완료되었습니다: ${media_directory}/mediamtx"
