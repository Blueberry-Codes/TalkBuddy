# TalkBuddy

A desktop AI chat and image generation app that runs completely on your own computer. No cloud, no account, no subscription. Your conversations never leave your device.

Built with Avalonia UI and LLamaSharp, targeting everyday, non-technical users.

---

## What It Does

**Chat:** Talk with a local AI model using any GGUF file, Ollama, or a llama.cpp server. Conversations are saved automatically and searchable from the sidebar.

**Image Studio:** Generate images from text descriptions using an in-process Stable Diffusion engine (no external server needed). Load any `.safetensors` model file and generate offline.

**Souls:** Give the AI a personality. Switch between built-in souls (Gentle Guide, Creative Writer, Code Buddy, Dungeon GM, and more) or create your own with Soul Forge.

**Agent Tools:** Let the AI read and write files in a workspace folder you choose. Ask it to write notes, summarize documents, or organize files, all without leaving the chat window.

**Documents and memory:** Attach PDF, Word (.docx), or text documents directly to a conversation, with visible excerpt limits and text snapshots saved with the chat. Open Memory to view, edit, and delete saved notes, or choose "Remember this" on a message.

**Optional guidance:** The model picker offers a rough memory guide. Help includes a fully opt-in first-chat guide that puts an editable starter in the chat box and waits for you to press Send.

---

## System Requirements

- Windows 10 or 11 (64-bit)
- Nothing else to install: the release includes everything TalkBuddy needs to run
- 8 GB RAM minimum; 16 GB recommended for larger models
- GPU: optional but strongly recommended for speed
  - NVIDIA GPU with CUDA 12 for best performance
  - CPU-only mode works without a GPU

---

## Quick Start

1. Download the [latest release](https://github.com/Blueberry-Codes/TalkBuddy/releases/latest) and extract it anywhere.
2. Run `TalkBuddy.exe`. The first time, Windows may say "Windows protected your PC": click **More info**, then **Run anyway** (more about this below).
3. On first launch, a welcome screen walks you through getting a model.
4. Click the model picker in the header, load a GGUF file, and start chatting.

The built-in How-To guide (📖 button in the header) covers everything in plain English.

### "Windows protected your PC"

The first time you start TalkBuddy, Windows may show a blue box saying it prevented an unrecognized app from starting. That's Microsoft Defender SmartScreen. It shows this for new apps that aren't signed with a paid certificate yet, until enough people have run them. It doesn't mean anything was found wrong with TalkBuddy.

To start TalkBuddy:

1. Click **More info** (the small link under the message).
2. Click **Run anyway**.

Windows remembers your choice, so it only asks again when you download a new version.

**Or skip the question entirely:** before you extract the zip, right-click it, choose **Properties**, tick **Unblock** at the bottom of the General tab, and click **OK**. Then extract it as usual.

**No "Run anyway" button?** Then Smart App Control is turned on (some new Windows 11 PCs have it). It only lets in apps that Microsoft already knows or that are signed, so it won't start TalkBuddy for now. You can turn it off in Windows Security, under App & browser control, Smart App Control settings. It's a safety feature, though, so only do that if you're comfortable with it.

---

## Getting Chat Models

Chat models are `.gguf` files you store on your computer. TalkBuddy points to whatever folder you choose.

Where to get them:
- HuggingFace (huggingface.co) - search for GGUF models
- Use the built-in model downloader: click the 🌐 Online Features button in the sidebar

Recommended starting point: a **Q4_K_M** quantized 7B or 8B model (Qwen 2.5, Mistral, or Phi-4 Mini). These run fast on most computers and need about 5-6 GB of RAM.

---

## Getting Image Models

Image models are `.safetensors` files. Store them in any folder and point TalkBuddy to it in Settings.

Where to get them:
- Civitai (civitai.com) - filter by "Checkpoint" type
- The built-in model browser (🌐 Online Features) opens a safe in-app browser for Civitai and HuggingFace

Recommended starting point: Stable Diffusion 1.5 or SDXL for general use. FLUX models give excellent quality but need extra encoder files (Image Studio will tell you exactly which ones are missing).

---

## Optional: Ollama and llama.cpp

TalkBuddy can also connect to Ollama or a llama.cpp server as backends. These offer additional features like larger context windows and simpler model management.

- **Ollama setup:** click 🌐 Online Features, then Ollama Setup
- **llama.cpp setup:** click 🌐 Online Features, then llama.cpp Server Setup (includes auto-installer)

---

## Features at a Glance

- 3 chat backends: LLamaSharp (in-process GGUF), Ollama, llama.cpp server
- GPU auto-detect: reads GGUF header and detected VRAM to pick the best loading strategy automatically
- 7 color themes including High Contrast (WCAG 2.1 AA) and Obsidian
- Adjustable chat font size (Small / Medium / Large)
- Simplified mode: hides sidebar and model picker for a clean chat-only view
- Soul Forge: procedural personality generator with 15 archetypes, 19 tones, and 28 domains
- Agent Tools: sandbox file system access via tool-calling (Ollama/llama.cpp) or prompt engineering (LLamaSharp)
- Conversation search, rename, delete, export to Markdown or plain text
- Image prompt history and named prompt library
- LoRA support, VAE selector, ControlNet, text encoders (CLIP-L, CLIP-G, T5, LLM)
- Crash protection: tracks model load state and skips a bad model on restart
- Companion app (TalkBuddyOnline): model downloader, Ollama setup, llama.cpp auto-installer

---

## What's Coming (Road to v1.0)

TalkBuddy is actively developed. Features planned before v1.0:

- **Image editing (img2img):** edit existing images with a text prompt, inpainting, and masking support
- **More Agent Tools:** web search and richer file operations
- **Soul Marketplace:** share and download community-made souls
- **Update checker:** in-app notifications when a new version is available
- **Installer:** a proper Windows installer to replace the portable zip

---

## Building from Source

Requires the .NET 10 SDK.

```
git clone https://github.com/Blueberry-Codes/TalkBuddy.git
cd TalkBuddy
dotnet build TalkBuddy.csproj
dotnet run
```

To build the companion app:

```
cd TalkBuddyOnline
dotnet build TalkBuddyOnline.csproj
dotnet run
```

LLamaSharp.Backend.Cuda12 is included as a NuGet dependency. If you don't have a CUDA GPU, the app falls back to CPU automatically. To build CPU-only without the CUDA package, remove the `LLamaSharp.Backend.Cuda12` line from `TalkBuddy.csproj`.

---

## Project Structure

```
TalkBuddy/             - Core chat and image gen app (zero network code)
TalkBuddyOnline/       - Companion app for internet features (separate csproj)
SoulForge/             - Standalone soul file generator (separate csproj)
Souls/                 - Built-in soul personality files (.md)
docs/                  - Implementation guides
```

---

## License

MIT. See LICENSE file.
