# Model lab: change a model and compare it

> **At a glance**
> - **What this page is for:** change an installed model's settings, compare the changed model with the original on the same benchmark tasks, and fine-tune a small model on this PC.
> - **Who needs it:** anyone who wants to test a model change before a machine uses it.
> - **Time:** a variant takes a minute to make. One comparison takes about 20 to 60 minutes per model.
> - **You need first:** a machine that runs Ollama with the model installed, and no plan running. For fine-tuning, also WSL with Ubuntu and an NVIDIA GPU, see [Fine-tuning](#fine-tuning).

Open the model lab from the Fleet web page. Its address ends in `/model-lab`. For the older measurements (context fit and benchmark imports) on the same name, see [model-lab.md](model-lab.md).

## What the lab does

The page has five sections:

1. **Make a model.** Teach a small open-weight model with your own chat examples, and load the result into Ollama. See [Fine-tuning](#fine-tuning).
2. **Examples.** Collect the chat examples to learn from. See [Datasets](#datasets).
3. **Results.** Follow a run, and ask the model before and after learning the same question. See [Follow a run](#follow-a-run).
4. **Compare.** Run two models on the same benchmark tasks, on the same machine, and read the results side by side. See [Compare models](#compare-models).
5. **Answer settings.** Make a new Ollama model from an installed one, with different settings. The new name starts with `lab-`. See [Variants](#variants).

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

1. Open the **Answer settings** section. Choose a machine and an installed model.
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

Datasets are made in the **Examples** section.

- A dataset is a JSONL file: one example per line, in the form `{"messages":[{"role":"system|user|assistant|tool","content":"..."}]}`. Each example needs at least one user turn and one assistant turn.
- Examples come from a file you upload (up to 20 MB) or from saved chats you pick. Nothing from a chat is used unless you pick that chat.
- You preview every example, remove any you do not want, and save the dataset under a name.
- A line that looks like a key, a token or a private key is flagged and left out by default. The check can miss things, so read the preview.
- The page warns when a dataset has fewer than 50 examples. 200 or more is better.
- Plan records keep no prompts or replies. To train on plan work, pick the saved chats that the plans ran in.

## Fine-tuning

Training adds a small set of weights (a LoRA adapter) to a small open-weight model, merges them, exports a GGUF file (the format Ollama loads) and adds the result to this PC's Ollama. It starts from the Hugging Face weights, because a model inside Ollama cannot be fine-tuned.

### Set it up once

Run the setup script below. The training script comes with the installed fleet. A run from source uses the copy in the source folder that you set on the Compare section.

The **Training engine** line in **Make a model** says whether the engine is ready. It opens by itself when something is wrong, and says what.

The hub's Ollama must have the stock model that belongs to your starting model. The lab never starts Ollama and does not download that model. Ollama may be off while a model learns: the finished model is then kept, and you add it later with **Add to Ollama**. The finished model goes into the hub's own Ollama, also when another engine serves the hub.

| Starting model | Stock model in Ollama |
|---|---|
| `unsloth/Qwen3.5-4B` | `qwen3.5:4b` |
| `unsloth/Qwen3.5-9B` | `qwen3.5:9b` |
| `unsloth/Qwen3-8B` | `qwen3:8b` |
| `unsloth/Qwen3-0.6B` (tiny, for trying it out) | `qwen3:0.6b` |

You can also type the name of another model on Hugging Face, with the Ollama model of the same family. The lab has no figures for such a model, so it shows no estimates.

### Make a model

Everything you choose is one **recipe**. The page keeps it in your browser. Three views show the same recipe, so a change in one shows in the others:

- **Guided** asks five questions, one at a time: your goal, the starting model, your examples, how hard it learns, and a last check. This is the view of a first visit.
- **Memory map** shows what lies on the graphics card, in normal memory and on the disk while the model learns. Pick a block to read what it is and to change its size. **When it answers** shows the same for the finished model. The context size there is only for trying out and changes nothing.
- **Workbench** shows everything at once: the recipe as a sentence, the memory map, and what your last change did to memory, time and disk space. You can undo that change.

To start:

1. Open **Make a model**. Pick a goal, a starting model and your examples. A goal fills in a starting model, how hard it learns and a name. You can change all of them.
2. Leave **Keep an untouched copy** on. It exports the starting model the same way, so you have a fair model to compare with.
3. Type a name, or keep the suggested one. Use 1 to 40 lowercase letters, digits, dots, hyphens or underscores, starting with a letter or digit.
4. Read the estimates and the list under **Ready to start?**, and put right what is not in order.
5. Press **Start learning**. The page goes to **Results**.

You should see, when the run has finished: `lab-<name>`, and `lab-<name>-base` for the untouched copy, in Ollama.

Teaching changes how a model answers. It is a poor way to give a model facts, and the page says so when you pick that goal. Give a normal model the document together with your question instead.

**The settings**

| On the page | Also called | Values | Starts at |
|---|---|---|---|
| Times through the examples | epochs | 1 to 10 | 3 |
| Fixed number of steps | maximum steps | 0 to 100000; 0 uses the times through the examples | 0 |
| How far each step goes | learning rate | above 0, at most 0.01 | 0.0002 |
| Longest example | maximum sequence length | 256 to 8192 tokens | 2048 |
| Room for what it learns | LoRA rank | 8, 16, 32 or 64 | 16 |
| Examples at once | batch size | 1 to 8 | 2 |
| Size of the finished file | quantization | Small (`q4_k_m`), Medium (`q5_k_m`) or Large (`q8_0`) | Small |
| Keep an untouched copy | baseline | yes or no | yes |

**The estimates**

The page works out the graphics memory, the time and the disk space for the recipe. These are rough estimates that no run has confirmed. The learning speeds behind the time are assumptions.

- **Fits**, **Tight fit** and **Probably too big** compare the recipe with your graphics card. For a poor fit the page offers changes that make room. A start is refused only when the learning needs more than the whole card.
- The untouched copy is not compressed while it is made, so it can need more memory than the learning. The page warns when it does not fit on the card, and a start with it is refused: leave the copy out, or choose a smaller model.
- The page counts four characters as one token to tell which examples are too long. The run counts with the model's own tokenizer, so the real number can differ.

**The ready checks**

The page asks the backend for these checks, and a start makes them again. A start is refused when one fails.

| Check | In order when |
|---|---|
| Training engine | WSL answers, the training environment works and the training script is there |
| Name | No other training job has the name, and Ollama has no model with a name that the job will make |
| Ollama | The hub's Ollama has the stock model, or is off. When it is off, the finished model is kept and can be added later |
| Graphics card | The job is not larger than the card by the estimate, no other lab job has the card, and no engine on this computer is known to be busy, loading or impossible to unload. What other programs hold is read when the job starts |
| Disk | The drive that holds WSL and the lab folder's drive each have the free space the job needs, and never less than 20 GB |
| Plan | No plan is running or approved |
| Other long jobs | No other lab job, fit measurement, Ollama update or engine install is running |

### Follow a run

**Results** lists the runs, newest first. A run has one part, or two with an untouched copy: first the copy, then the teaching. You can close the page; the run goes on.

- The stages show where the run is, from getting ready to adding the model to Ollama. While it learns, the page shows the step and, after a while, the learning time left.
- The curve shows the loss: how far off the model's answers are. Lower is closer to your examples. A sentence under it says what the curve means. A very low loss can mean that the model repeats your examples word for word.
- The page says how many examples were left out, because they were too long or held no answer.
- **Stop** ends the run. What it learned is lost; your examples and settings stay.
- When Ollama did not take the finished model, the run says so and keeps the file. Start Ollama and press **Add to Ollama**. The rules of a start apply: no plan or other lab job runs, and engines on the graphics card give their model back.
- **Make another like this** fills in a new recipe with the settings of an earlier run.

When a run fails, the page says where it ended. For three failures it also says what to change:

| Failure | What the page suggests |
|---|---|
| The graphics card ran out of memory | While making the untouched copy: leave the copy out. While teaching: halve the longest example, down to 512 tokens, then halve the examples at once, then choose a smaller model |
| Every example was too long | Double the longest example, up to 8192 tokens, or shorten the examples |
| A drive was full | Free some space, or choose a smaller model |

**Use these settings** fills in a new recipe with the change. Nothing starts by itself. For any other failure, **Technical details** has the message, the last lines of the output, the versions and the path of the log.

### See whether it helped

A finished run can put one question to the untouched copy and to the trained model.

1. Open the run in **Results** and type a question of up to 4,000 characters. Something like your examples, but not copied from them, says the most.
2. Press **Ask both**. The models are loaded and asked one after the other. Each may take up to five minutes.
3. Read the two answers. They have no names yet. Choose the better one, or **No difference**. Then the page says which was which.

Both models get the same fixed options, so their answers can be compared. An answer is at most 1,024 tokens long. Without an untouched copy you get one answer. The page shows the last question of each run until the backend restarts. One question is a first impression, so ask a few.

A question needs Ollama running with both models in it. It is refused while a plan is running or approved, or while another long job runs. No plan can start until it has been answered.

**Set up the benchmark** opens the Compare section with both models picked. It needs an untouched copy, and a hub that runs Ollama: the Compare section lists only machines that do. When another engine serves the hub, the section says so and names the setting to change.

### Rules

- Only one lab job runs at a time, and none while a plan is running or approved. No plan can start while a training job runs.
- The computer does not go to sleep by itself while a lab job runs. Closing a laptop's lid or choosing Sleep still stops it.
- A training job has the hub's graphics card to itself. Before it starts, Junie Local, Magnitude and Strata on this computer are asked to give their model back, and the models that this PC's Ollama has loaded are unloaded. The start is refused when an engine does not give the card back. Then the card's memory is read. When other programs, such as a game, still hold more than a quarter of it (or 2 GiB on a small card) after about 15 seconds, or when it cannot be read, the start is refused too. A question to a trained model and the test of a new training engine follow the same rule.
- Until the job ends, a fleet request that would load a model on this computer's card is refused with `409` and the reason. A model that runs on the processor alone can still answer. The machine counts as in use, not as broken. The job starts no engine afterwards; each loads its model again on its next request. Programs outside the fleet are not held back, so the lab reads the card's memory every 15 seconds while a run is at work. When less than 512 MiB is free twice in a row, the lab ends the run, and the page says why.
- A run that writes nothing for about 30 minutes is ended too, so that one that hangs does not keep the card. A very slow first download of a starting model can also be the cause.
- Training learns from the assistant turns only; system and user turns are not trained on. If the chat template has no usable markers, the job trains on the full text instead and the page says so. An example longer than the limit is left out rather than cut.
- If the backend restarts during a job, the job shows as interrupted, and what is left of its run is ended. A model that was finished by then can still be added to Ollama.
- The graphics card stays reserved until WSL has said that the run has ended. When WSL does not answer, the run shows what to do.
- The 4-bit training kernels are Unsloth's own; the bitsandbytes package is not needed.
- An untouched copy is kept in WSL and used again for the same starting model, file size and engine versions.
- Deleting a job removes the models it made and its files. The kept untouched copy in WSL stays.
- With 16 GB of graphics memory, training is limited to about 9B-parameter models with 4-bit LoRA. The larger models that plans use get settings variants only.
- Exported models can lose tool calling, which plan runs need. The lab takes the chat template from the stock Ollama model, and shows when Ollama reports no tool support. A model without it can chat, but it cannot read files or work on plans.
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

The **Make a model** section has a **Training engine** line. Open it to see the engine's card. It says which `unsloth` and `unsloth_zoo` versions are in use.

1. **Check for updates** asks PyPI for the newest `unsloth` release and the `unsloth_zoo` release it needs. It asks only when you click, never in the background.
2. **Update to** builds a new environment in `envs/<version>` in WSL, with the setup script and the versions you were offered. It then runs a small test: Qwen3-0.6B, three steps on eight chat examples, trained on the answers only, exported as a GGUF file. The test has the graphics card to itself, as a training job does. Only when the test passes is the new environment made the one in use. The update takes several minutes and several gigabytes of disk.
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
