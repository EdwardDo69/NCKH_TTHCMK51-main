#!/usr/bin/env bash
set -euo pipefail

if [[ ${CONDA_DEFAULT_ENV:-} != nckh ]]; then
    printf 'Hãy chạy conda activate nckh trước.\n' >&2
    exit 1
fi

project="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
runtime="$project/uploads/.ollama/runtime"
ollama_bin="${OLLAMA_BIN:-$runtime/bin/ollama}"
if [[ ! -x "$ollama_bin" ]]; then
    ollama_bin="$(command -v ollama)" || {
        printf 'Cần cài Ollama hoặc đặt OLLAMA_BIN đến tệp thực thi.\n' >&2
        exit 1
    }
fi

if [[ -z ${OLLAMA_HOST:-} ]]; then
    bridge="$(ip -4 -o addr show dev docker0 2>/dev/null | awk 'NR == 1 {split($4, addr, "/"); print addr[1]}' || true)"
    export OLLAMA_HOST="${bridge:-127.0.0.1}:11434"
fi
export OLLAMA_MODELS="${OLLAMA_MODELS:-$project/uploads/.ollama/models}"
export OLLAMA_NO_CLOUD=1

if [[ ${1:-serve} != serve ]]; then
    exec "$ollama_bin" "$@"
fi

gpu="$(nvidia-smi -i 0 --query-gpu=uuid,driver_version --format=csv,noheader,nounits)"
IFS=',' read -r gpu_uuid driver <<< "$gpu"
driver="${driver//[[:space:]]/}"
export CUDA_VISIBLE_DEVICES="$gpu_uuid"
export OLLAMA_CONTEXT_LENGTH="${OLLAMA_CONTEXT_LENGTH:-65536}"
export OLLAMA_NUM_PARALLEL="${OLLAMA_NUM_PARALLEL:-1}"

# The host's 470 series driver can expose GPU 0 through Vulkan.
if (( ${driver%%.*} < 550 )); then
    export OLLAMA_VULKAN=1
    export VK_ICD_FILENAMES="${VK_ICD_FILENAMES:-/usr/share/vulkan/icd.d/nvidia_icd.json}"
    if [[ -z ${GGML_VK_VISIBLE_DEVICES:-} ]]; then
        vulkaninfo="$runtime/bin/vulkaninfo"
        if [[ ! -x "$vulkaninfo" ]]; then
            vulkaninfo="$(command -v vulkaninfo)" || {
                printf 'Cần vulkaninfo để xác định GPU Vulkan theo UUID của NVIDIA GPU 0.\n' >&2
                exit 1
            }
        fi
        vulkan_index="$("$vulkaninfo" 2>/dev/null | awk -v uuid="${gpu_uuid#GPU-}" '
            /^GPU[0-9]+:/ {device = $1; sub(/^GPU/, "", device); sub(/:$/, "", device)}
            $1 == "deviceUUID" && tolower($3) == tolower(uuid) && !found {print device; found = 1}
        ')"
        if [[ ! "$vulkan_index" =~ ^[0-9]+$ ]]; then
            printf 'Vulkan chưa nhận diện được NVIDIA GPU 0 (%s).\n' "$gpu_uuid" >&2
            exit 1
        fi
        export GGML_VK_VISIBLE_DEVICES="$vulkan_index"
    fi
    printf 'Ollama dùng NVIDIA GPU 0 (%s), Vulkan %s, địa chỉ %s.\n' "$gpu_uuid" "$GGML_VK_VISIBLE_DEVICES" "$OLLAMA_HOST"
else
    export OLLAMA_VULKAN=0
    printf 'Ollama dùng NVIDIA GPU 0 (%s), CUDA, địa chỉ %s.\n' "$gpu_uuid" "$OLLAMA_HOST"
fi

exec "$ollama_bin" serve
