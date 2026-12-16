#!/usr/bin/env bash
# Builds the model lab environment inside WSL (Ubuntu 22.04) in user space.
# No sudo, no apt, no pip bootstrap: uv comes from its standalone installer.
#
# Usage: setup.sh [--env <dir>] [--unsloth <version>] [--unsloth-zoo <version>] [--llama-ref <tag>] [<unsloth-source-dir>]
#
#   No source folder: unsloth and unsloth_zoo are installed from PyPI at the versions in
#   runtime.json beside this script (keys: unsloth, unsloth_zoo, llama_cpp_tag). Without that file,
#   or a key in it, the defaults below are used. MODELLAB_LLAMA_REF overrides the llama.cpp tag.
#   A source folder (it needs pyproject.toml and unsloth/): unsloth is built from a copy of its
#   package folder, so no build output lands in the checkout; the studio and unsloth_cli folders
#   are not copied. unsloth_zoo is still installed from PyPI at the pinned version.
#   --env <dir>: the Python environment goes into <dir> (an absolute path) instead of
#   <fleet home>/venv, for example <fleet home>/envs/<version> when an update installs a new one.
#   --unsloth, --unsloth-zoo and --llama-ref give the versions to install in place of the ones in
#   runtime.json (the update of the training environment passes them). Each one is checked before use.
#
# Re-running the script skips what is already in place. llama.cpp is built at the pinned tag and
# checked for the files the runner needs; the tag is written to llama-cpp-version.txt.
set -euo pipefail

usage() {
    echo "Usage: $0 [--env <dir>] [--unsloth <version>] [--unsloth-zoo <version>] [--llama-ref <tag>] [<unsloth-source-dir>]" >&2
}

ENV_DIR=""
SRC_IN=""
OPT_UNSLOTH=""
OPT_ZOO=""
OPT_LLAMA=""
while [ "$#" -gt 0 ]; do
    case "$1" in
        --env)
            if [ "$#" -lt 2 ]; then
                echo "--env needs a folder" >&2
                usage
                exit 2
            fi
            ENV_DIR="$2"
            shift 2
            ;;
        --unsloth|--unsloth-zoo|--llama-ref)
            if [ "$#" -lt 2 ]; then
                echo "$1 needs a value" >&2
                usage
                exit 2
            fi
            case "$2" in
                ""|*[!A-Za-z0-9._+-]*)
                    echo "$1 has unexpected characters: '$2'" >&2
                    exit 2
                    ;;
            esac
            case "$1" in
                --unsloth) OPT_UNSLOTH="$2" ;;
                --unsloth-zoo) OPT_ZOO="$2" ;;
                --llama-ref) OPT_LLAMA="$2" ;;
            esac
            shift 2
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        -*)
            echo "Unknown option: $1" >&2
            usage
            exit 2
            ;;
        *)
            if [ -n "$SRC_IN" ]; then
                echo "Give at most one unsloth source folder" >&2
                usage
                exit 2
            fi
            SRC_IN="$1"
            shift
            ;;
    esac
done

if [ -n "$SRC_IN" ] && { [ ! -f "$SRC_IN/pyproject.toml" ] || [ ! -d "$SRC_IN/unsloth" ]; }; then
    echo "Not an unsloth checkout (needs pyproject.toml and unsloth/): $SRC_IN" >&2
    exit 2
fi
if [ -n "$ENV_DIR" ]; then
    case "$ENV_DIR" in
        /*) ;;
        *)
            echo "--env needs an absolute folder: $ENV_DIR" >&2
            exit 2
            ;;
    esac
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
RUNTIME_FILE="$SCRIPT_DIR/runtime.json"
# Defaults, used when runtime.json is missing or does not give a value.
DEFAULT_UNSLOTH_VERSION="2026.12.9"
DEFAULT_ZOO_VERSION="2026.12.7"
DEFAULT_LLAMA_REF="b13258"

FLEET_HOME="${FLEET_MODELLAB_HOME:-$HOME/fleet-modellab}"
VENV="${ENV_DIR:-$FLEET_HOME/venv}"
VENV_PY="$VENV/bin/python"
LLAMA_DIR="$FLEET_HOME/llama.cpp"
JOBS_DIR="$FLEET_HOME/jobs"
HF_DIR="$FLEET_HOME/hf"
SRC_COPY="$FLEET_HOME/unsloth-src"
CONSTRAINTS="$VENV/constraints.txt"
SRC_STAMP="$VENV/unsloth-src.sha256"
LLAMA_VERSION_FILE="$FLEET_HOME/llama-cpp-version.txt"
UV_BIN_DIR="$HOME/.local/bin"
UV="$UV_BIN_DIR/uv"
PY_VERSION="${MODELLAB_PYTHON:-3.12}"
TORCH_BACKEND="${MODELLAB_TORCH_BACKEND:-auto}"
LLAMA_REPO="${MODELLAB_LLAMA_REPO:-https://github.com/ggerganov/llama.cpp}"

log() {
    printf '[setup] %s\n' "$*"
}

# A hash of the unsloth source files that the copy is made from. Changes to them change the hash.
source_hash() {
    (
        cd "$SRC_IN"
        for f in pyproject.toml README.md LICENSE MANIFEST.in; do
            if [ -f "$f" ]; then sha256sum "$f"; fi
        done
        find unsloth -name '__pycache__' -prune -o -type f -print0 | sort -z | xargs -0 sha256sum
    ) | sha256sum | cut -d' ' -f1
}

# The installed version of a package in the environment, or nothing.
installed_version() {
    "$VENV_PY" -c 'import importlib.metadata as m, sys; print(m.version(sys.argv[1]))' "$1" 2>/dev/null || true
}

# Prints unsloth, unsloth_zoo and llama_cpp_tag, one per line: runtime.json where it gives a value, else the defaults.
read_runtime() {
    "$VENV_PY" - "$RUNTIME_FILE" "$DEFAULT_UNSLOTH_VERSION" "$DEFAULT_ZOO_VERSION" "$DEFAULT_LLAMA_REF" <<'PYEOF'
import json
import os
import sys

path = sys.argv[1]
keys = ("unsloth", "unsloth_zoo", "llama_cpp_tag")
values = dict(zip(keys, sys.argv[2:5]))
if os.path.isfile(path):
    try:
        with open(path, encoding="utf-8") as handle:
            data = json.load(handle)
    except ValueError:
        sys.exit("runtime.json is not valid JSON: " + path)
    for key in keys:
        if isinstance(data, dict) and isinstance(data.get(key), str) and data[key].strip():
            values[key] = data[key].strip()
for key in keys:
    print(values[key])
PYEOF
}

# Every llama.cpp file and folder the runner and unsloth need. Missing ones are named and the script stops.
check_llama_layout() {
    local missing=""
    [ -x "$LLAMA_DIR/llama-quantize" ] || missing="$missing llama-quantize"
    [ -f "$LLAMA_DIR/convert_hf_to_gguf.py" ] || missing="$missing convert_hf_to_gguf.py"
    [ -d "$LLAMA_DIR/conversion" ] || missing="$missing conversion/"
    [ -d "$LLAMA_DIR/gguf-py" ] || missing="$missing gguf-py/"
    if [ -n "$missing" ]; then
        echo "llama.cpp in $LLAMA_DIR is missing:$missing" >&2
        exit 1
    fi
}

mkdir -p "$FLEET_HOME" "$LLAMA_DIR" "$JOBS_DIR" "$HF_DIR"

# 1. uv, into user space.
if [ ! -x "$UV" ]; then
    if command -v uv >/dev/null 2>&1; then
        UV="$(command -v uv)"
    else
        log "installing uv into $UV_BIN_DIR"
        mkdir -p "$UV_BIN_DIR"
        curl -LsSf https://astral.sh/uv/install.sh | env UV_INSTALL_DIR="$UV_BIN_DIR" UV_NO_MODIFY_PATH=1 sh
    fi
fi
if [ ! -x "$UV" ]; then
    echo "uv was not installed at $UV" >&2
    exit 1
fi
log "uv: $("$UV" --version)"

# 2. Virtual environment (no pip or ensurepip needed; uv builds it). A Python managed by uv is used
#    because it ships the C headers Triton needs to compile; a distribution Python often lacks them.
if [ ! -x "$VENV_PY" ]; then
    log "creating venv at $VENV with Python $PY_VERSION"
    "$UV" venv --python "$PY_VERSION" --python-preference only-managed "$VENV"
fi
export PATH="$VENV/bin:$UV_BIN_DIR:$PATH"

# The pinned versions, read once the environment's Python exists.
RUNTIME_VALUES="$(read_runtime)"
UNSLOTH_VERSION="${OPT_UNSLOTH:-$(printf '%s\n' "$RUNTIME_VALUES" | sed -n 1p)}"
ZOO_VERSION="${OPT_ZOO:-$(printf '%s\n' "$RUNTIME_VALUES" | sed -n 2p)}"
LLAMA_REF="${OPT_LLAMA:-${MODELLAB_LLAMA_REF:-$(printf '%s\n' "$RUNTIME_VALUES" | sed -n 3p)}}"
for value in "$UNSLOTH_VERSION" "$ZOO_VERSION" "$LLAMA_REF"; do
    case "$value" in
        ""|*[!A-Za-z0-9._+-]*)
            echo "A pinned version is empty or has unexpected characters: '$value'" >&2
            exit 2
            ;;
    esac
done
log "pins: unsloth $UNSLOTH_VERSION, unsloth_zoo $ZOO_VERSION, llama.cpp $LLAMA_REF"

# 3. cmake (pip wheel) into the venv, so the llama.cpp build needs no sudo.
log "installing cmake into venv"
"$UV" pip install --python "$VENV_PY" cmake

# 4. torch with CUDA. Pinned versions are recorded so later installs keep them.
if ! "$VENV_PY" -c "import torch, sys; sys.exit(0 if torch.version.cuda else 1)" >/dev/null 2>&1; then
    log "installing torch with CUDA (backend $TORCH_BACKEND)"
    "$UV" pip install --python "$VENV_PY" --torch-backend "$TORCH_BACKEND" torch torchvision
fi
"$UV" pip freeze --python "$VENV_PY" | grep -E '^(torch|torchvision)==' > "$CONSTRAINTS" || true

# 5. unsloth and unsloth_zoo. Only the extras the runner uses (huggingface and gguf) are installed.
if [ -n "$SRC_IN" ]; then
    # From a copy of the package folder (non-editable). Skipped while the source hash is unchanged and
    # unsloth and unsloth_zoo are installed.
    SRC_HASH="$(source_hash)"
    if [ "$(cat "$SRC_STAMP" 2>/dev/null || true)" = "$SRC_HASH" ] \
        && [ -n "$(installed_version unsloth)" ] \
        && [ "$(installed_version unsloth_zoo)" = "$ZOO_VERSION" ]; then
        log "unsloth source unchanged; skipping the copy and install"
    else
        rm -rf "$SRC_COPY"
        mkdir -p "$SRC_COPY"
        cp -a "$SRC_IN/unsloth" "$SRC_COPY/unsloth"
        for f in pyproject.toml README.md LICENSE MANIFEST.in; do
            if [ -f "$SRC_IN/$f" ]; then
                cp -a "$SRC_IN/$f" "$SRC_COPY/$f"
            fi
        done
        # Only the Apache package is built; studio and unsloth_cli are not copied.
        find "$SRC_COPY/unsloth" -name '__pycache__' -prune -exec rm -rf {} +

        log "installing unsloth (huggingface and gguf extras) from the copy, unsloth_zoo $ZOO_VERSION"
        "$UV" pip install --python "$VENV_PY" \
            --torch-backend "$TORCH_BACKEND" \
            --constraint "$CONSTRAINTS" \
            "unsloth[huggingface,gguf] @ file://$SRC_COPY" \
            "unsloth_zoo==$ZOO_VERSION"
        printf '%s\n' "$SRC_HASH" > "$SRC_STAMP"
    fi
else
    if [ "$(installed_version unsloth)" = "$UNSLOTH_VERSION" ] \
        && [ "$(installed_version unsloth_zoo)" = "$ZOO_VERSION" ]; then
        log "unsloth $UNSLOTH_VERSION and unsloth_zoo $ZOO_VERSION already installed"
    else
        log "installing unsloth $UNSLOTH_VERSION and unsloth_zoo $ZOO_VERSION from PyPI"
        "$UV" pip install --python "$VENV_PY" \
            --torch-backend "$TORCH_BACKEND" \
            --constraint "$CONSTRAINTS" \
            "unsloth[huggingface,gguf]==$UNSLOTH_VERSION" \
            "unsloth_zoo==$ZOO_VERSION"
    fi
fi

# 6. llama.cpp (CPU build) at the pinned tag. The runner points unsloth at this folder with
#    UNSLOTH_LLAMA_CPP_PATH and UNSLOTH_LLAMA_CPP_SCRIPTS_DIR, so the converter and llama-quantize
#    come from here. A clone at another tag is moved to the pinned one and rebuilt.
if [ ! -f "$LLAMA_DIR/CMakeLists.txt" ]; then
    log "cloning llama.cpp at $LLAMA_REF"
    git clone --depth 1 --branch "$LLAMA_REF" "$LLAMA_REPO" "$LLAMA_DIR"
elif [ "$(git -C "$LLAMA_DIR" describe --tags --exact-match 2>/dev/null || true)" != "$LLAMA_REF" ]; then
    log "moving llama.cpp to $LLAMA_REF"
    git -C "$LLAMA_DIR" fetch --depth 1 origin "refs/tags/$LLAMA_REF:refs/tags/$LLAMA_REF"
    git -C "$LLAMA_DIR" checkout "$LLAMA_REF"
    rm -f "$LLAMA_DIR/llama-quantize"
fi
if [ ! -x "$LLAMA_DIR/llama-quantize" ]; then
    log "building llama.cpp tools (CPU)"
    cmake -S "$LLAMA_DIR" -B "$LLAMA_DIR/build" \
        -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF \
        -DGGML_CUDA=OFF -DLLAMA_CURL=OFF
    cmake --build "$LLAMA_DIR/build" --config Release -j"$(nproc)" \
        --target llama-quantize llama-cli llama-server
    find "$LLAMA_DIR/build/bin" -maxdepth 1 -type f -name 'llama-*' -exec cp {} "$LLAMA_DIR/" \;
fi
check_llama_layout
printf '%s\n' "$LLAMA_REF" > "$LLAMA_VERSION_FILE"

# 7. Import check. unsloth must be imported first (unsloth_zoo refuses to load on its own). The
#    llama.cpp variables are the ones the runner sets, so this checks the same build; the zoo's own
#    check then confirms the quantizer and the converter it will use.
log "import check"
# Importing unsloth writes a cache into the current folder, so it is not a source checkout, and the
# generated files go to a scratch folder that is removed afterwards.
cd "$FLEET_HOME"
CHECK_SCRATCH="$FLEET_HOME/scratch/setup-check"
mkdir -p "$CHECK_SCRATCH"
UNSLOTH_LLAMA_CPP_PATH="$LLAMA_DIR" \
UNSLOTH_LLAMA_CPP_SCRIPTS_DIR="$LLAMA_DIR" \
UNSLOTH_LLAMA_CPP_OFFLINE=1 \
UNSLOTH_AUTO_INSTALL=0 \
UNSLOTH_BNB_SHIM=1 \
UNSLOTH_COMPILE_LOCATION="$CHECK_SCRATCH/unsloth_compiled_cache" \
"$VENV_PY" - "$LLAMA_DIR" <<'PYEOF'
import sys

import unsloth  # noqa: F401  (import check; must come first)
import torch
from unsloth_zoo.llama_cpp import check_llama_cpp

quantizer, converter = check_llama_cpp(sys.argv[1])
print("torch", torch.__version__, "| CUDA build", torch.version.cuda,
      "| CUDA available", torch.cuda.is_available())
print("llama.cpp quantizer:", quantizer)
print("llama.cpp converter:", converter)
PYEOF
rm -rf "$CHECK_SCRATCH"
log "done: $FLEET_HOME (environment $VENV)"
