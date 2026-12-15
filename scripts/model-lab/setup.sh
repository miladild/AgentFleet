#!/usr/bin/env bash
# Builds the model lab environment inside WSL (Ubuntu 22.04) in user space.
# No sudo, no apt, no pip bootstrap: uv comes from its standalone installer.
#
# Usage: setup.sh <unsloth-source-dir>
#
# Only the Apache-2.0 `unsloth` package is installed. A copy of its package
# folder is made under the fleet home first, so no build output lands in the
# checkout, and the AGPL `studio` and `unsloth_cli` folders are left out.
# Re-running the script skips what is already in place. The unsloth copy and
# install are skipped while the source files are unchanged (a stamp file holds
# their hash). llama.cpp is pinned to MODELLAB_LLAMA_REF; the tag built is
# written to llama-cpp-version.txt, which the runner reports in status.json.
set -euo pipefail

if [ "$#" -ne 1 ]; then
    echo "Usage: $0 <unsloth-source-dir>" >&2
    exit 2
fi

SRC_IN="$1"
if [ ! -f "$SRC_IN/pyproject.toml" ] || [ ! -d "$SRC_IN/unsloth" ]; then
    echo "Not an unsloth checkout (needs pyproject.toml and unsloth/): $SRC_IN" >&2
    exit 2
fi

FLEET_HOME="${FLEET_MODELLAB_HOME:-$HOME/fleet-modellab}"
VENV="$FLEET_HOME/venv"
VENV_PY="$VENV/bin/python"
LLAMA_DIR="$FLEET_HOME/llama.cpp"
JOBS_DIR="$FLEET_HOME/jobs"
HF_DIR="$FLEET_HOME/hf"
SRC_COPY="$FLEET_HOME/unsloth-src"
CONSTRAINTS="$FLEET_HOME/constraints.txt"
SRC_STAMP="$FLEET_HOME/unsloth-src.sha256"
LLAMA_VERSION_FILE="$FLEET_HOME/llama-cpp-version.txt"
UV_BIN_DIR="$HOME/.local/bin"
UV="$UV_BIN_DIR/uv"
PY_VERSION="${MODELLAB_PYTHON:-3.12}"
TORCH_BACKEND="${MODELLAB_TORCH_BACKEND:-auto}"
LLAMA_REPO="${MODELLAB_LLAMA_REPO:-https://github.com/ggerganov/llama.cpp}"
# The llama.cpp release tag the lab is tested with (the checkout in the lab folder). Set MODELLAB_LLAMA_REF to pin another tag.
LLAMA_REF="${MODELLAB_LLAMA_REF:-b13258}"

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
    log "creating venv with Python $PY_VERSION"
    "$UV" venv --python "$PY_VERSION" --python-preference only-managed "$VENV"
fi
export PATH="$VENV/bin:$UV_BIN_DIR:$PATH"

# 3. cmake (pip wheel) into the venv, so the llama.cpp build needs no sudo.
log "installing cmake into venv"
"$UV" pip install --python "$VENV_PY" cmake

# 4. torch with CUDA. Pinned versions are recorded so later installs keep them.
if ! "$VENV_PY" -c "import torch, sys; sys.exit(0 if torch.version.cuda else 1)" >/dev/null 2>&1; then
    log "installing torch with CUDA (backend $TORCH_BACKEND)"
    "$UV" pip install --python "$VENV_PY" --torch-backend "$TORCH_BACKEND" torch torchvision
fi
"$UV" pip freeze --python "$VENV_PY" | grep -E '^(torch|torchvision)==' > "$CONSTRAINTS" || true

# 5. unsloth from a copy of the package folder (non-editable). Skipped while the source hash is unchanged
#    and unsloth is installed.
SRC_HASH="$(source_hash)"
if [ "$(cat "$SRC_STAMP" 2>/dev/null || true)" = "$SRC_HASH" ] && "$UV" pip show unsloth --python "$VENV_PY" >/dev/null 2>&1; then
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

    log "installing unsloth (huggingface and gguf extras) from the copy"
    "$UV" pip install --python "$VENV_PY" \
        --torch-backend "$TORCH_BACKEND" \
        --constraint "$CONSTRAINTS" \
        "unsloth[huggingface,gguf] @ file://$SRC_COPY"
    printf '%s\n' "$SRC_HASH" > "$SRC_STAMP"
fi

# 6. llama.cpp (CPU build) at the pinned tag. unsloth looks for llama-quantize in ./llama.cpp,
#    so the runner works from $FLEET_HOME. A clone at another tag is moved to the pinned one and rebuilt.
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
if [ ! -x "$LLAMA_DIR/llama-quantize" ]; then
    echo "llama-quantize was not built in $LLAMA_DIR" >&2
    exit 1
fi
printf '%s\n' "$LLAMA_REF" > "$LLAMA_VERSION_FILE"

# 7. Import check.
log "import check"
# Importing unsloth writes a cache into the current folder, so it must not be a source checkout.
cd "$FLEET_HOME"
"$VENV_PY" - <<'PYEOF'
import torch
import unsloth  # noqa: F401  (import check only)
print("torch", torch.__version__, "| CUDA build", torch.version.cuda,
      "| CUDA available", torch.cuda.is_available())
PYEOF
log "done: $FLEET_HOME"
