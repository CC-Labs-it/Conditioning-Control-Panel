# Local AI guide

Local AI lets you chat with the companion through an AI model that runs on your own graphics card. You download a model once, then it works without internet. As the page in the app says: "What you type to it stays on this PC."

The models are uncensored roleplay models. They are for adults only.

This guide is for the new app, for Linux and Windows. The older Windows app uses a separate program, Ollama, which this guide does not cover.

> **What has been tested:** the real thing has only run on one Linux laptop, with an NVIDIA RTX 5070 (8 GB). **Windows and AMD cards are untested.** They may work, but nobody has checked.

1. [What you need](#what-you-need)
2. [Install it](#install-it)
3. [Choose a model](#choose-a-model)
4. [Memory: the two sliders](#memory-the-two-sliders)
5. [Test on this PC](#test-on-this-pc)
6. [When something goes wrong](#when-something-goes-wrong)
7. [Start over](#start-over)

## What you need

- **An NVIDIA or AMD graphics card.** Its own memory (graphics memory, also called VRAM) decides which models fit. The smallest model suits a 6 GB card. Intel graphics are not supported.
- **Disk space.** Models take 5 to 36 GB. The engine, the program that runs the model, comes on top of that. The app tells you when it needs extra room.
- **Internet for the download.**

What your card can run:

| Card | Models | Tested |
|---|---|---|
| NVIDIA RTX 50 | All models that fit. ExLlamaV3 and Basalt models need NVIDIA driver 580 or newer, and Basalt on Linux also needs glibc 2.38 or newer and driver 580.95.05 or newer. On Linux, Basalt does not work with 615 drivers older than 615.71.09. | Only an RTX 5070 laptop on Linux, without the Basalt model |
| Other NVIDIA from GTX 16 or RTX 20 | All models that fit, except Basalt models. ExLlamaV3 models need NVIDIA driver 580 or newer. | No |
| Older NVIDIA | Only the llama.cpp models | No |
| AMD (Linux) | ExLlamaV3 (via ROCm) and llama.cpp models on supported RDNA cards (gfx10 to gfx12). Needs `/dev/kfd` and `video` or `render` group access; older or unknown cards fall back to llama.cpp (Vulkan). | No (untested) |
| AMD (Windows) | Only the llama.cpp models (Vulkan) | No |

ExLlamaV3, llama.cpp and Basalt are the engines. Each row in the model list belongs to one, and the app downloads it for you. Basalt runs on RTX 50 cards from 8 GB up (using RAM offload on 8, 12 and 16 GB cards, and fully on the card on 24 GB), and has not been tested by us on real hardware yet.

## Install it

1. Open **Companion**, then **AI**, and find the **Local AI** section.
2. The app checks your PC and marks one model as **Good starting point**: the best one that fits fully on your graphics card. It is already selected.
3. Press the **Download** button. It shows the size, for example "Download 5.0 GB". With NVIDIA software in the download, the page first shows links to NVIDIA's terms. By downloading you accept them, and they require you to be an adult.
4. Wait. After the engine download you see "Unpacking the engine", which takes a while. You can press **Cancel** and continue later: the download goes on where it stopped.
5. If chat already uses Local AI, the model now starts by itself. Otherwise press **Start**, which switches chat to it.

Loading can take a few minutes. When the page says the model "is running", you can chat.

**Stop** turns it off and frees the graphics memory. It stays off until you press **Start**.

## Choose a model

You choose, and your choice stays until you change it, also after a stress test. The model marked **Good starting point** is only a suggestion. To try another, select it in the list and press **Download**. Models that do not fit are in the closed list "Models that do not run on this PC now".

What to pick when (the page says this for your own PC, under "Which model to pick"):

- **Best roleplay:** the highest score that runs here. On a smaller card that model often runs partly from RAM: it needs a lot of free RAM and the processor works hard while it replies.
- **Best roleplay without using RAM:** the highest score that fits fully on the card. It hardly uses the processor.
- **Most room for videos or a game:** the model that takes the least graphics memory.
- **In doubt:** start the model and press **Test this PC**. The page then shows your own results for each model and memory size you tested: reply speed, dropped frames, and the lowest free graphics memory and RAM. A model without results says "Not tested on this PC".

What the list shows:

- **Roleplay score** goes from 0 to 100, higher is better. It is the average of three roleplay scores from [Caliper Bench](https://caliperbench.com).
- **Card size** is the graphics card a row is meant for. A model can have several rows.
- **In RAM** means the model is too big for that card, so part of it runs from your PC's normal memory. This is slower. **Free RAM needed** is what must be free before you start.
- **16k** and **64k** are how much the model remembers, see [the sliders](#memory-the-two-sliders).
- **≈** means estimated. Figures without it were measured on the test laptop, or are plain file sizes.

<!-- models: from the catalog, checked by LocalAiGuideTests -->
| Model | Roleplay score | Engine | Licence |
|---|---|---|---|
| [Dark Thoughts V2 31B](https://huggingface.co/s1arsky/Gemma-4-Dark-Thoughts-V2-31B-exl3-4.0bpw) | 69.7 | ExLlamaV3 | apache-2.0 |
| [Dark Thoughts V2 31B](https://huggingface.co/mradermacher/Gemma-4-Dark-Thoughts-V2-31B-i1-GGUF) | 69.7 | llama.cpp | apache-2.0 |
| [MeroMero 26B uncensored](https://huggingface.co/TornButter/G4-MeroMero-26B-A4B-it-uncensored-heretic-exl3-5bpw) | 68.1 | ExLlamaV3 | apache-2.0 |
| [MeroMero 26B uncensored](https://huggingface.co/mradermacher/G4-MeroMero-26B-A4B-it-uncensored-heretic-i1-GGUF) | 68.1 | llama.cpp | apache-2.0 |
| [Qwen4 35B Unbound v2.0](https://huggingface.co/giacomoferretti/Qwen4-35B-A3B-Unbound-v2.0-EXL3-3.65bpw-hq2-h6-ng8) | ≈ 66.9 | ExLlamaV3 | apache-2.0 |
| [Qwen4 35B Unbound v2.0](https://huggingface.co/nokeepai/Qwen4-35B-A3B-Unbound-Basalt) | ≈ 66.9 | Basalt | apache-2.0 |
| [Starry Ocean 12B Heretic](https://huggingface.co/mradermacher/G4-Starry-Ocean-12B-heretic-i1-GGUF) | 63.4 | llama.cpp | apache-2.0 |
| [Gemma 4 12B StyleTune](https://huggingface.co/isogen/Gemma-4-12B-StyleTune-exl3-4bpw) | 58.1 | ExLlamaV3 | none listed |
| [Castor E4B v1a](https://huggingface.co/BeaverAI/Castor-E4B-v1a-GGUF) | 48.6 | llama.cpp | none listed |
| [Nyx-RP-9B V2 Preview](https://huggingface.co/Indexnusrefather/Nyx-RP-9B-V2-Preview) | 41.7 | llama.cpp | apache-2.0 |

| Card size | Model | On the graphics card, 16k | On the graphics card, 64k | In RAM | Free RAM needed | Size on disk |
|---|---|---|---|---|---|---|
| 6 GB | Castor E4B v1a | 3.5 GB | 4.3 GB | - | - | 5.0 GB |
| 8 GB | Nyx-RP-9B V2 Preview | 5.6 GB | 7.1 GB | - | - | 5.3 GB |
| 8 GB | MeroMero 26B uncensored (ExLlamaV3) | ≈ 6.2 GB | ≈ 6.2 GB | ≈ 13.9 GB | ≈ 19.6 GB | 18.4 GB |
| 8 GB | Qwen4 35B Unbound v2.0 (ExLlamaV3) | 6.2 GB | 6.2 GB | ≈ 11.0 GB | ≈ 16.7 GB | 36.2 GB |
| 8 GB | Qwen4 35B Unbound v2.0 (Basalt) | ≈ 6.2 GB | ≈ 6.2 GB | ≈ 14.8 GB | ≈ 21.5 GB | 32.0 GB |
| 12 GB | Starry Ocean 12B Heretic | ≈ 8.4 GB | ≈ 9.3 GB | - | - | 6.9 GB |
| 12 GB | Gemma 4 12B StyleTune | ≈ 9.2 GB | ≈ 9.7 GB | - | - | 7.8 GB |
| 12 GB | MeroMero 26B uncensored (ExLlamaV3) | ≈ 9.3 GB | ≈ 9.4 GB | ≈ 10.7 GB | ≈ 16.4 GB | 18.4 GB |
| 12 GB | Qwen4 35B Unbound v2.0 (ExLlamaV3) | ≈ 9.4 GB | ≈ 9.5 GB | ≈ 7.8 GB | ≈ 13.5 GB | 36.2 GB |
| 12 GB | Qwen4 35B Unbound v2.0 (Basalt) | ≈ 9.4 GB | ≈ 9.4 GB | ≈ 11.6 GB | ≈ 18.3 GB | 32.0 GB |
| 16 GB | MeroMero 26B uncensored (llama.cpp) | ≈ 13.0 GB | ≈ 14.1 GB | - | - | 11.5 GB |
| 16 GB | MeroMero 26B uncensored (ExLlamaV3) | ≈ 13.3 GB | ≈ 13.4 GB | ≈ 6.7 GB | ≈ 12.4 GB | 18.4 GB |
| 16 GB | Qwen4 35B Unbound v2.0 (ExLlamaV3) | ≈ 13.3 GB | ≈ 13.5 GB | ≈ 3.8 GB | ≈ 9.5 GB | 36.2 GB |
| 16 GB | Qwen4 35B Unbound v2.0 (Basalt) | ≈ 13.4 GB | ≈ 13.4 GB | ≈ 7.6 GB | ≈ 14.2 GB | 32.0 GB |
| 24 GB | Dark Thoughts V2 31B (ExLlamaV3) | ≈ 19.2 GB | ≈ 21.6 GB | - | - | 17.7 GB |
| 24 GB | Dark Thoughts V2 31B (llama.cpp) | ≈ 19.0 GB | ≈ 23.0 GB | - | - | 15.6 GB |
| 24 GB | MeroMero 26B uncensored (ExLlamaV3) | ≈ 19.9 GB | ≈ 20.5 GB | - | - | 18.4 GB |
| 24 GB | Qwen4 35B Unbound v2.0 (ExLlamaV3) | ≈ 18.2 GB | ≈ 19.0 GB | - | - | 36.2 GB |
| 24 GB | Qwen4 35B Unbound v2.0 (Basalt) | ≈ 21.6 GB | ≈ 22.2 GB | - | - | 32.0 GB |
<!-- /models -->

The RAM figures are for 16k. At 64k it is up to 1 GB more.

**Licence** is what the model's maker allows. "None listed" means we found no licence for it. Each model name links to its page.

**About models that run partly from RAM:** their RAM figures are calculated, and their speed on your PC is not known beforehand. That is why none of them is the starting point until you have tested it. They also need a processor with AVX2 and FMA (two built-in features that old or very cheap processors can lack). The app leaves two physical processor cores free for video and the desktop, using up to 8 threads for offloaded experts. We ran only one of them, ExLlamaV3 Qwen4, on one Linux laptop with an RTX 5070 (8 GB). With as much in RAM and as many processor threads as the app uses, it wrote 42 to 60 tokens per second while nothing else was running. In earlier runs, on a busy laptop, it was 5 to 17. Basalt RAM offload has not been run by us yet. On Windows, Basalt caps page-locked expert RAM at 45% of total RAM (14.4 GB on a 32 GB PC), so on an 8 GB card with 32 GB RAM the coldest experts fall back to streaming from SSD.

**Speed:** a token is a piece of a word. While a model runs, the page shows its reply speed after the first reply. 15 tokens per second or more is recommended. Below that, a smaller model is faster.

## Memory: the two sliders

**How much it remembers** sets how much of the chat the model can look back on. It starts at 16k, about 16,000 tokens, and goes up to 64k. More takes more graphics memory, or more RAM if the model runs partly from RAM. Below the slider you see "Graphics memory needed", "Extra compared with 16k" and "Left after that". For a model that runs partly from RAM, the extra is mostly RAM.

**Keep free for games** is graphics memory the model must leave alone. It starts at 1.0 GB and is passed directly to the engine when it starts. Raise it if you play a game or run other heavy programs at the same time. If raising it leaves too little room for the current model, the app switches to a smaller model that fits or stops local AI.

If the model is running, changing a slider loads it again.

## Test on this PC

Once a model is running, you can test it beside real app load (videos, overlays and screen reading) from the **Local AI** section. The test sends prompts scaled to your chosen context length, checks reply speed, dropped frames and lowest free memory, and saves the result for that model, context and PC. If the app or PC goes down during a test, the next launch reports which step failed and offers a lighter choice. **Reset local AI** clears saved test results too.

## When something goes wrong

Read the message in the **Local AI** section first. It usually has a **Try Again** button.

| Message | What to do |
|---|---|
| No supported graphics card found | Local AI needs an NVIDIA or AMD card. The online companion works without one. |
| No model fits right now | Close games and other programs, or lower **Keep free for games**. |
| Does not fit in free graphics memory | Pick a smaller model, or close other programs. |
| Not enough free RAM | Pick a smaller model, or close other programs. |
| Not enough disk space | Free the amount it names, then press **Try Again**. |
| No connection | Check your internet, then press **Try Again**. |
| The download was damaged | Press **Try Again**. Only the damaged part is fetched again. |
| The download did not work | Press **Try Again**, or pick another model. |
| Local AI cannot save its files | The disk is full, or the app's folder is read-only. Fix that, then press **Try Again**. |
| Another copy of the app is using local AI | Close the other copy, then press **Try Again**. |
| ExLlamaV3 or Basalt models are not offered | If the message names a driver version, update the NVIDIA driver and restart the PC. The exact limits are under [What you need](#what-you-need). If it says the card is too old, use a llama.cpp model. If it says your Linux version is too old, use another model. |
| It stopped answering and is restarting | Wait, this can take a few minutes. |
| Local AI could not run | Press **Try Again**. If it keeps failing, close other programs or pick a smaller model. If it says it did not stop, restart the PC. |
| Stopped by panic | The panic key also stops local AI. Press **Start** when you want it back. Your downloads are kept. After a restart of the app it can start by itself: press **Stop** if you do not want that. |

Replies are slow? Pick a smaller model, or one that does not use RAM.

## Start over

If nothing helps, press **Reset local AI** at the bottom of the section.

1. "Reset local AI?" **Yes** stops local AI, restores its settings, and removes the engine and unfinished downloads.
2. "Delete the downloaded models too?" You only see this if you have a finished model. **No** keeps your models, so you do not have to download them again.

Then install again as above. If you kept your models, only the engine has to be downloaded.

If the page says "The reset is not finished", it lists what it could not remove. Close programs that use those files, then reset again.

Still stuck? Ask in [Discord](https://discord.gg/YxVAMt4qaZ). Say which graphics card, system and model you have, and copy the message. Reports from Windows and AMD users help most, because nobody has tested those yet.
