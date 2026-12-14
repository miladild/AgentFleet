# Model lab: change a model and compare it

> **At a glance**
> - **What this page is for:** change an installed model's settings, compare the changed model with the original on the same benchmark tasks, and (being built) fine-tune a small model on this PC.
> - **Who needs it:** anyone who wants to test a model change before a machine uses it.
> - **Time:** a variant takes a minute to make. One comparison takes about 20 to 60 minutes per model.
> - **You need first:** a machine that runs Ollama with the model installed, and no plan running. For fine-tuning, also WSL with Ubuntu and an NVIDIA GPU, see [Fine-tuning](#fine-tuning).

Open the model lab from the Fleet web page. Its address ends in `/model-lab`. For the older measurements (context fit and benchmark imports) on the same name, see [model-lab.md](model-lab.md).

## What the lab does

1. **Variants.** Make a new Ollama model from an installed one, with different settings. The new name starts with `lab-`.
2. **Compare.** Run the original and the variant on the same benchmark tasks, on the same machine, and read the results side by side.
3. **Fine-tune (being built).** Train a small adapter on a small open-weight model with your own chat examples, and load the result into Ollama.

Nothing here changes your fleet configuration. A machine never switches to a variant on its own. Using a variant in a plan is your decision.

Terms such as machine, plan and step are in the [glossary](glossary.md). A **variant** is a model with changed settings. **Ollama** is the program that runs models on each machine.

**Status:** the Variants and Compare sections are in the page. Datasets and training are being built: the page does not save datasets or start training yet. The sections below describe what is in place and what is being built.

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

A comparison runs the candidate script and the benchmark tasks from a Fleet source checkout. This is the folder that holds `scripts/Test-CandidateModel.ps1` and `bench/tasks`. Set it once on the Compare section. The page checks that the folder holds the script, and checks it again on each start.

### Run a comparison

1. Choose the machine. Choose the baseline (the original model) and the candidate (the variant, or another model). Both must already be installed on that machine. The lab does not download them.
2. Choose the tasks and the number of runs for each task. The page marks one run as weak evidence and suggests three.
3. Start. The baseline runs first, then the candidate. Each runs on that machine alone, using the script's `-SingleNode` mode. Every step uses that model, so no other model answers part of the run, including on the hub's machine.
4. Read the table. For each task it shows, for both sides: whether the hidden tests passed, the plan status, attempts, minutes and the failure class. Totals are at the foot. Hidden tests are tests the models never see.

Rules:

- One lab job runs at a time. A second start is refused until the first ends.
- A comparison is refused while a plan is running or approved. The page says so.
- Stop ends only the process the comparison started.
- If the backend restarts during a comparison, the comparison shows as interrupted, not as running.
- Finished sides are also imported into the benchmark results on the Models tab of **Config**.

### Read it with care

One run of one task is weak evidence. A model can pass or fail a task by chance, and the minutes vary from run to run. A single pass takes about 20 to 60 minutes per model. Use the table as a reason to test further, not as proof that a variant is better. Look for the same difference across several tasks and at least three runs each.

The comparison reports counts. It does not rank models, and it says nothing about tasks you did not run.

## Datasets (being built)

The page does not save datasets yet. The format and rules below are the ones the page is being built to enforce.

- A dataset is a JSONL file: one example per line, in the form `{"messages":[{"role":"system|user|assistant|tool","content":"..."}]}`. Each example needs at least one user turn and one assistant turn.
- Examples come from a file you upload (up to 20 MB) or from saved chats you pick. Nothing from a chat is used unless you pick that chat.
- You preview every example, remove any you do not want, and save the dataset under a name.
- A line that looks like a key, a token or a private key is flagged and left out by default.
- The page warns when a dataset has fewer than 50 examples.
- Plan records keep no prompts or replies. "From runs" therefore means the saved chats that the plans ran in.

## Fine-tuning

The page is being built to do the following. The training controls are not on the page yet.

- Train a LoRA adapter (a small set of added weights) on a small base model, merge it, export a GGUF file (the format Ollama loads), and register the result as a variant.
- Compare a trained variant with the same base model exported the same way with no training. That is the fair baseline, not the original download.
- Training starts from the Hugging Face weights, because a model inside Ollama cannot be fine-tuned.
- Training needs the whole graphics card. The lab will unload this PC's Ollama models before a run, refuse to start while a plan runs, and allow one lab job at a time, with a stop.
- With 16 GB of graphics memory, training is limited to about 9B-parameter models with 4-bit LoRA. The larger models that plans use get settings variants only.
- Exported models often lose tool calling, and plan runs need it. The lab takes the chat template from a matching stock Ollama model, and refuses to compare a variant that does not report tool support.
- Not included: full fine-tuning, reinforcement learning, and vision or audio models.

Already in the code: the contract for putting an exported GGUF file into Ollama as a lab variant (`IModelLabRegistrar`). The training job that calls it is being built.

### What exists now: setup script and runner

The setup script and the training runner are in `scripts/model-lab/`. You can run them by hand now. The training controls on the page come later.

**Requirements**

- Windows with WSL, and an Ubuntu distribution. The script was written for Ubuntu 22.04.
- An NVIDIA graphics card, with its driver installed on Windows. WSL uses that driver.
- Internet access from WSL, for the downloads.
- About 6 to 8 GB of disk space for the environment, plus the model downloads.
- No `sudo`. The script installs into your user space.

**Run it**

From the Fleet source checkout, inside WSL, give the script the folder of an Unsloth source checkout. That folder must contain `pyproject.toml` and an `unsloth` folder.

    bash scripts/model-lab/setup.sh /path/to/unsloth

**What it installs**

All of it goes into a folder named `fleet-modellab` in your Ubuntu home folder. Models, datasets and outputs stay there.

- `uv`, a Python package manager, installed into your user space.
- A Python virtual environment, Python 3.12 by default, with torch built for CUDA and cmake.
- The `unsloth` package. The script copies its package folder first, so the build writes nothing into your checkout. Only the Apache-2.0 package is copied. The Studio and command-line folders are left out.
- llama.cpp, built for the CPU. Its tools do the GGUF conversion and quantizing.
- An import check at the end.

Running the script again skips what is already in place.

### Licences

- The `unsloth` library is Apache-2.0. The lab's runner imports only this library, and writes its own code against its public interface.
- Unsloth Studio and its command-line tool are AGPL-3.0. The lab does not use them, and the repository holds no code from them.
- Fleet itself is MIT.

Next: [Configuration](configuration.md), [Troubleshooting](troubleshooting.md)
