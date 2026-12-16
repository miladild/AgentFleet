# Model lab: change a model and compare it

> **At a glance**
> - **What this page is for:** change an installed model's settings, compare the changed model with the original on the same benchmark tasks, and fine-tune a small model on this PC.
> - **Who needs it:** anyone who wants to test a model change before a machine uses it.
> - **Time:** a variant takes a minute to make. One comparison takes about 20 to 60 minutes per model.
> - **You need first:** a machine that runs Ollama with the model installed, and no plan running. For fine-tuning, also WSL with Ubuntu and an NVIDIA GPU, see [Fine-tuning](#fine-tuning).

Open the model lab from the Fleet web page. Its address ends in `/model-lab`. For the older measurements (context fit and benchmark imports) on the same name, see [model-lab.md](model-lab.md).

## What the lab does

1. **Variants.** Make a new Ollama model from an installed one, with different settings. The new name starts with `lab-`.
2. **Compare.** Run the original and the variant on the same benchmark tasks, on the same machine, and read the results side by side.
3. **Datasets.** Collect chat examples to train on.
4. **Training.** Train a small adapter on a small open-weight model with your own chat examples, and load the result into Ollama.

Nothing here changes your fleet configuration. A machine never switches to a variant on its own. Using a variant in a plan is your decision.

Terms such as machine, plan and step are in the [glossary](glossary.md). A **variant** is a model with changed settings. **Ollama** is the program that runs models on each machine.

## Variants

### Which settings reach plan runs

Each setting in the variant form says whether plan runs use it. Changed values appear next to the base values. Settings that do not reach plan runs stay editable, but they look quieter.

| Settings | Reach plan runs? | Why |
|---|---|---|
| temperature, top_p, top_k, min_p, repeat_penalty, seed, stop | Yes | Fleet sends none of these to plan workers, so your value is used. The routing call sets its own temperature. |
| num_ctx (context size) | No | Fleet sends its own context size on every request. |
| num_predict (output limit) | No | Fleet sends its own output limit on every request. |
| system (system prompt) | No | Fleet sends its own instructions with every request, in place of a system prompt. |

The reason is the request, not the model. Fleet puts its own context size, output limit and instructions into each request, which overrides the variant. Fleet leaves the sampling settings unset, so the variant's values apply.

Limits checked on save:

- temperature 0 to 2; top_p, min_p 0 to 1; repeat_penalty 0 to 2; top_k 0 to 1000; seed a whole number.
- stop: up to 8 entries of up to 100 characters each.
- system prompt: up to 8000 characters.

### Make a variant

1. Open the Variants section. Choose a machine and an installed model.
2. Change the settings you need. Leave the rest as they are.
3. Type a name. `lab-` is added when you leave it out. Save.

You should see the variant in the list, with its base model. When the lab creates the variant, it checks whether Ollama reports tool support for it, and records the answer.

Rules:

- Only machines that run Ollama appear. Vision machines and OpenAI-compatible servers are not used.
- The machine is chosen by its configured name. No address is typed in the page.
- A name that already exists on that machine is refused.
- Delete removes the model from the machine and its record. The lab deletes only the variants it created.

## Compare models

### Set the source folder

A comparison runs the candidate script and the benchmark tasks from a Fleet source checkout. This is the folder that holds `scripts/Test-CandidateModel.ps1` and `bench/tasks`. Set it once on the Compare section. The folder must be a full path on a drive of this computer: network shares, mapped drives and relative paths are refused. The page checks that the folder holds the script, and checks it again on each start.

### Run a comparison

1. Choose the machine. Choose the baseline (the original model) and the candidate (the variant, or another model). Both must already be installed on that machine. The lab does not download them. Each step runs in the sandbox your configuration names, so when that is Docker on this PC, Docker must be running, or the runs end as blocked.
2. Choose the tasks and the number of runs for each task. The page marks one run as weak evidence and suggests three.
3. Start. The baseline runs first, then the candidate. Each runs on that model alone, using the script's `-SingleNode` mode. Every step uses that model, so no other model answers part of the run, including on the hub's machine. Files and checks run in a worker workspace: the machine's own, or, when it has none (the hub never has one), another worker's. At least one worker needs a workspace.
4. Read the table. For each task it shows, for both sides: whether the hidden tests passed, the plan status, attempts, minutes and the failure class. Totals are at the foot. Hidden tests are tests the models never see.

Rules:

- One lab job runs at a time. A second start is refused until the first ends.
- A comparison is refused while a plan is running or approved. The page says so. A plan that starts during a comparison ends the comparison.
- Stop ends only the processes the comparison started, including its temporary benchmark backend on port 8010.
- If the backend restarts during a comparison, the comparison shows as interrupted, not as running.
- Finished sides are also imported into the benchmark results on the Models tab of **Config**.

### Read it with care

One run of one task is weak evidence. A model can pass or fail a task by chance, and the minutes vary from run to run. A single pass takes about 20 to 60 minutes per model. Use the table as a reason to test further, not as proof that a variant is better. Look for the same difference across several tasks and at least three runs each.

The comparison reports counts. It does not rank models, and it says nothing about tasks you did not run.

## Datasets

- A dataset is a JSONL file: one example per line, in the form `{"messages":[{"role":"system|user|assistant|tool","content":"..."}]}`. Each example needs at least one user turn and one assistant turn.
- Examples come from a file you upload (up to 20 MB) or from saved chats you pick. Nothing from a chat is used unless you pick that chat.
- You preview every example, remove any you do not want, and save the dataset under a name.
- A line that looks like a key, a token or a private key is flagged and left out by default. The check can miss things, so read the preview.
- The page warns when a dataset has fewer than 50 examples.
- Plan records keep no prompts or replies. To train on plan work, pick the saved chats that the plans ran in.

## Fine-tuning

Training adds a small set of weights (a LoRA adapter) to a small open-weight model, merges them, exports a GGUF file (the format Ollama loads) and adds the result to this PC's Ollama. It starts from the Hugging Face weights, because a model inside Ollama cannot be fine-tuned.

### Set it up once

Run the setup script below, and set the source folder on the Compare section. The Training section says what is missing when the computer is not ready.

### Start a job

1. Open the Training section. Choose a base model and a saved dataset, and type a name.
2. Leave the untrained baseline on. It exports the base model the same way, so you have a fair model to compare against.
3. Optional: change the epochs, the maximum steps, the learning rate or the longest example in tokens.
4. Start. The page shows the stage, the step and the loss. You can stop the job.

You should see `lab-<name>`, and `lab-<name>-base` for the baseline, in Ollama. A finished job offers to open the Compare section with both picked.

Rules:

- Only one lab job runs at a time, and none while a plan is running or approved.
- A job is refused when the drive that holds WSL, or the lab folder's drive, has less than 20 GB free.
- Training needs the whole graphics card, so models that this PC's Ollama has loaded are unloaded first.
- Training learns from the assistant turns only; system and user turns are not trained on. If the chat template has no usable markers, the job trains on the full text instead and the status says so. An example longer than the token limit is left out rather than cut, and the status counts the examples left out.
- The 4-bit training kernels are Unsloth's own; the bitsandbytes package is not needed.
- Deleting a job removes the models it made and its files.
- With 16 GB of graphics memory, training is limited to about 9B-parameter models with 4-bit LoRA. The larger models that plans use get settings variants only.
- Exported models can lose tool calling, which plan runs need. The lab takes the chat template from a matching stock Ollama model, and shows whether Ollama reports tool support. A model without it cannot be compared.
- Not included: full fine-tuning, reinforcement learning, and vision or audio models.

The WSL distribution and the Ollama address are settings: see `FLEET_MODELLAB_WSL_DISTRO` and `FLEET_MODELLAB_OLLAMA` in [environment variables](environment-variables.md).

### The setup script

The setup script and the training runner are in `scripts/model-lab/`.

**Requirements**

- Windows with WSL, and an Ubuntu distribution. The script was written for Ubuntu 22.04.
- An NVIDIA graphics card, with its driver installed on Windows. WSL uses that driver.
- Internet access from WSL, for the downloads.
- About 6 to 8 GB of disk space for the environment, plus the model downloads.
- No `sudo`. The script installs into your user space.

**Run it**

From the Fleet source checkout, inside WSL, run the script. It installs the pinned `unsloth` and `unsloth_zoo` packages from PyPI, at the versions in `scripts/model-lab/runtime.json`.

    bash scripts/model-lab/setup.sh

To install from an Unsloth source checkout instead, give its folder. That folder must contain `pyproject.toml` and an `unsloth` folder.

    bash scripts/model-lab/setup.sh /path/to/unsloth

To install the Python environment into another folder, for example for an update, give `--env` an absolute path. The default is `venv` in the lab folder.

    bash scripts/model-lab/setup.sh --env ~/fleet-modellab/envs/2026.12.9

**What it installs**

All of it goes into a folder named `fleet-modellab` in your Ubuntu home folder. Models, datasets and outputs stay there.

- `uv`, a Python package manager, installed into your user space.
- A Python virtual environment, Python 3.12 by default, with torch built for CUDA and cmake.
- The `unsloth` and `unsloth_zoo` packages at the pinned versions, with only the Hugging Face and GGUF extras. From a source checkout, the script copies the package folder first, so the build writes nothing into the checkout; the Studio and command-line folders are left out.
- llama.cpp, built for the CPU at the pinned tag. Its tools do the GGUF conversion and quantizing. The runner points unsloth at this build and never downloads a converter; the script checks that the build has every file the runner needs.
- An import check at the end.

Running the script again skips what is already in place.

### Update the training engine

The Training section starts with a **Training engine** card. It says which `unsloth` and `unsloth_zoo` versions are in use.

1. **Check for updates** asks PyPI for the newest `unsloth` release and the `unsloth_zoo` release it needs. It asks only when you click, never in the background.
2. **Update to** builds a new environment in `envs/<version>` in WSL, with the setup script and the versions you were offered. It then runs a small test: Qwen3-0.6B, three steps on eight chat examples, trained on the answers only, exported as a GGUF file. Only when the test passes is the new environment made the one in use. The update takes several minutes and several gigabytes of disk.
3. **Roll back to** makes the earlier environment the one in use again. The one you leave becomes the earlier one.

The environment keeps at most two folders: the one in use and the earlier one. llama.cpp keeps its pinned tag; an update does not move it.

Rules:

- An update is refused while a plan runs or is approved, while another lab job runs, or while another update runs. A training job waits for an update the same way.
- Stop ends the update and removes the new environment. Once the switch to the new environment has begun, the update cannot be stopped.
- A failed or stopped update leaves the environment in use alone. The card shows the last lines of the setup or test output.
- If the backend restarts during an update, the update shows as interrupted and its new environment is removed. The environment in use is not changed.
- The first update from the venv that the setup script made keeps that venv as the earlier environment, so a rollback returns to it. Its versions are not recorded, so the card calls it `venv`.
- The new environment's folder is named after its `unsloth` version.

### Licences

- The `unsloth` library is Apache-2.0. The lab's runner imports only this library, and writes its own code against its public interface.
- Unsloth Studio and its command-line tool are AGPL-3.0. The lab does not use them, and the repository holds no code from them.
- The `unsloth` library depends on `unsloth_zoo`, which is installed with it. Its package says LGPL-3.0-or-later, but its source files carry a mix of LGPL-3.0 and AGPL-3.0 headers. The lab installs it into its own environment and does not copy or ship any of its code. If you distribute that environment, or run a modified copy as a service for other people, read its licences first.
- Fleet itself is MIT.

Next: [Configuration](configuration.md), [Troubleshooting](troubleshooting.md)
