# TalkBuddy

A friendly AI companion that runs entirely on your own computer. Chat with it, talk to it out loud, show it pictures and documents, and have it paint pictures and film short videos. No cloud, no account, no subscription: what you say never leaves your computer.

Made for everyday people, including people who are new to computers or AI. Everything is explained in plain English, and the built-in How-To guide covers the rest.

---

## What It Does

**Chat with a soul.** A soul is a personality for the AI: a gentle guide, a writing partner, a coding buddy, a game master, and more. Make your own in the Souls window by rolling traits and picking a glow color, then say hello before you save. Conversations save themselves into the journal on the left, where you can search, rename and export them. Models that think before they answer can also answer right away (the "think" chip in the message box).

**Talk out loud.** TalkBuddy reads replies aloud in 27 voices, and you can speak instead of typing. Hands-free conversation listens, notices when you've finished, answers, and listens again. Each soul can have its own voice.

**Show it things.** Attach PDFs, Word documents and text files to a chat, or drop or paste a picture and ask about it (with a chat model that can see).

**Paint pictures in the Lightbox.** Describe a picture and paint it. Restyle a photo, erase or redraw part of it, or describe a change in words. "Make it bigger" makes a sharper copy twice or four times the size, and **Enhance** paints in real new detail as it does (fur, skin, leaves, fabric; it uses RelayVSR, which the helper can fetch). A soul can polish your description first, and it can paint right in the chat too: just ask, or type `/picture` and a description. Works with Stable Diffusion 1.5 and SDXL, FLUX.1 and FLUX.2, Z-Image, Qwen-Image, Krea 2, MOSS-Image, SD3 and more.

**Film short videos in the Video Studio.** Describe a scene, bring a picture to life, or give a first and a last picture and film what happens in between. "Keep going" makes a take longer, styles change the look, and any take can be saved as an MP4 that plays on phones and websites. Works with Wan 2.1 and 2.2, and LTX-2.3, which makes sound too.

**Keep everything in the Album.** Every picture and clip, sorted by day, with favorites. Open one to edit it, make it bigger, bring it to life, or ask the soul about it.

**Remember and help out.** Memory keeps notes the soul can read back later. Tools let it read and write files in one folder you choose, and it asks before it changes anything (you can turn that off).

**Make it yours.** Eight color themes including High contrast, three text sizes, gentle animations, and a simple view with just the chat.

---

## Private by Design

TalkBuddy comes as two programs:

- **TalkBuddy** has no internet code at all. Your chats, pictures, videos and voice stay on your computer.
- **The online helper** (TalkBuddyOnline) is a separate program that downloads things for TalkBuddy: models, the engines that run them, and voice files. It only goes online when you open it.

The standard release download contains TalkBuddy and its online helper. Optional chat-engine and picture-engine zips let you bring those engines with you instead of asking the helper to download them. Releases may also include a slim offline package with TalkBuddy and both built-in engines, but without the online helper. Model and voice files are separate in every package.

---

## What You Need

- Windows 10 or 11 (64-bit)
- Nothing else to install: the release includes everything TalkBuddy needs to run
- 16 GB of memory recommended (8 GB works with small chat models). See [Running several things at once](#running-several-things-at-once) below.
- A graphics card is optional for chat, which also runs on the processor, just more slowly. NVIDIA cards are fastest. AMD and Intel cards are supported too (through Vulkan), though they've been tested less.
- Pictures, and videos even more so, want a graphics card. Videos have been tested on a 12 GB NVIDIA card.
- Room for models: each one is a file of about 2 GB to 20 GB or more
- An internet connection only to download models, through the online helper. After that, TalkBuddy works offline.

The helper's **Get started** window looks at your graphics card, memory, processor and free disk space, rates each suggested chat model for your computer, and marks the best fit.

### Running several things at once

Chat, pictures and voice can all be used in one session. They share your computer like this:

| | Graphics card | Memory |
|---|---|---|
| **Chat** | The model, as much of it as fits | The rest of the model, if it doesn't fit on the card |
| **Pictures** | Copies of the picture model's parts while it paints | About the size of the picture model and its helper files, kept ready for the next picture |
| **Voice** | None | About 1 GB while speaking, and about 1 GB more for a few seconds after you speak |
| **Enhance** | Nearly all of it: about 9 GB for a 2048 result, 14 GB for 4096 | About the size of RelayVSR (5.3 GB) while it works |
| **Videos** | All of it | The video model and its helper files |

- **Chat and pictures:** chat waits while a picture is being painted. When the chat model and the picture model don't both fit on your graphics card, the chat model also steps aside while painting and comes back afterwards. You can change that in Settings > Pictures ("Pause the chat model while painting").
- **Enhance** needs most of the graphics card for a few seconds, so the chat model steps aside the same way when the two don't fit together. NVIDIA cards borrow system memory when a big result needs more than the card has: slower, but it works.
- **Videos:** the Video Studio needs the whole graphics card, so the chat model steps aside while it films and comes back with your next message.
- **Voice** runs on the processor, so it never competes for the graphics card.
- **Memory:** add up the memory column for what you use together, plus about 4 GB for Windows. If the total is close to what your computer has, Windows starts using the disk and everything slows down. Closing the Lightbox frees the memory its picture model was using.

---

## Quick Start

1. Open the [latest release](https://github.com/Blueberry-Codes/TalkBuddy/releases/latest), download the standard app zip (TalkBuddy-vX.Y.Z-win-x64.zip), and extract it anywhere.
2. Run `TalkBuddy.exe`. The first time, Windows may say "Windows protected your PC": click **More info**, then **Run anyway** (more about this below).
3. TalkBuddy needs a model to talk with. Click **Get a model for me**: the online helper opens and gets two things, the engine that runs models and one model you pick from a short list.
4. Start chatting.

Pictures, videos and voice each need their own files. When something is missing, TalkBuddy says what it is, and the online helper can download it.

### Which release zip?

- **Standard app** (TalkBuddy-vX.Y.Z-win-x64.zip): recommended for most people. It contains TalkBuddy and the online helper. The helper can install the chat and picture engines when you need them.
- **Chat engine** (TalkBuddy-vX.Y.Z-chat-engine.zip) and **picture engine** (TalkBuddy-vX.Y.Z-picture-engine.zip): optional add-ons. Extract either beside TalkBuddy.exe; each adds its engine folder. You can skip both if you use the helper.
- **Offline bundle** (TalkBuddy-vX.Y.Z-win-x64-offline.zip): for a computer that should not go online. It contains TalkBuddy and both built-in engines, without the online helper. To fit under GitHub's upload limit, classic chat uses Vulkan or CPU when available and classic pictures use CPU; the bundled built-in engines keep their CUDA support. Models, voice files, and other model downloads are separate.

The **Updates** card in the online helper can download and install the standard TalkBuddy update, the chat engine, the picture engine, or any combination. TalkBuddy and the helper update in the folder you already use, then TalkBuddy reopens from that same folder, so your desktop shortcut stays valid. The updater checks each selected zip against GitHub's SHA-256 digest before it changes anything. Save your work and close TalkBuddy when the helper asks; keep the helper open until the update starts.

The automatic updater first arrives in TalkBuddy 1.2.1. To move from 1.2.0 to 1.2.1, close TalkBuddy and its helper, then extract the standard app zip over your existing TalkBuddy folder once. Your existing shortcut still points to the right place. Updates after that can be installed from the helper.

Your `Souls` and any engine you leave unchecked stay in place. The slim offline bundle has no online helper, so update that installation by downloading the matching offline zip and extracting it over the same folder.

The How-To guide (in the **More** menu, top right) explains everything in plain English.

### "Windows protected your PC"

The first time you start TalkBuddy, Windows may show a blue box saying it prevented an unrecognized app from starting. That's Microsoft Defender SmartScreen. It shows this for new apps that aren't signed with a paid certificate yet, until enough people have run them. It doesn't mean anything was found wrong with TalkBuddy.

To start TalkBuddy:

1. Click **More info** (the small link under the message).
2. Click **Run anyway**.

Windows remembers your choice, so it only asks again when you download a new version.

**Or skip the question entirely:** before you extract the zip, right-click it, choose **Properties**, tick **Unblock** at the bottom of the General tab, and click **OK**. Then extract it as usual.

**No "Run anyway" button?** Then Smart App Control is turned on (some new Windows 11 PCs have it). It only lets in apps that Microsoft already knows or that are signed, so it won't start TalkBuddy for now. You can turn it off in Windows Security, under App & browser control, Smart App Control settings. It's a safety feature, though, so only do that if you're comfortable with it.

---

## Models

TalkBuddy uses model files you keep on your own computer, in folders you choose:

- **Chat models** are `.gguf` files. The helper's Get started window suggests a few. Most GGUF chat models from Hugging Face work, as long as the built-in engine knows the model's kind; a model newer than your engine may need **Check for newer** in the helper. A `Q4_K_M` file of a 7B to 12B model is a good start on most computers.
- **Picture models** are `.safetensors` or `.gguf` files, from Hugging Face or Civitai.
- **Video models** are Wan or LTX files from Hugging Face.

The online helper has a browser for Hugging Face and Civitai that sends downloads to the right folders, and a downloader for links.

Many picture and video models need helper files, such as a VAE or a text encoder. TalkBuddy reads each model file to work out exactly which ones (it doesn't guess from the name), shows a tick or a cross for each, and a **Get it** button fetches what's missing.

---

## Other Ways to Run Chat Models

TalkBuddy runs models itself with its built-in engine (llama.cpp). If you already use **Ollama** or a **llama.cpp server**, TalkBuddy can talk to those instead (Settings), and the online helper can set up either one.

TalkBuddy also keeps a classic engine inside itself (LLamaSharp for chat, StableDiffusion.NET for pictures), so it can still chat and paint without the built-in engines.

---

## Building from Source

Requires the .NET 10 SDK.

```
git clone https://github.com/Blueberry-Codes/TalkBuddy.git
cd TalkBuddy
dotnet build TalkBuddy.csproj
dotnet run
```

The online helper:

```
cd TalkBuddyOnline
dotnet run
```

TalkBuddy looks for `TalkBuddyOnline.exe` next to itself, and hides the helper's buttons when it isn't there. To try the two together, publish both into one folder:

```
dotnet publish TalkBuddy.csproj -c Release -r win-x64 --self-contained -o publish/dev
dotnet publish TalkBuddyOnline/TalkBuddyOnline.csproj -c Release -r win-x64 --self-contained -o publish/dev
```

`package.ps1` builds the release artifacts. For a four-zip release, run:

- **`.\package.ps1 -Version 1.2.1`** for the standard app zip.
- **`.\package.ps1 -Version 1.2.1 -ChatEngineOnly`** for the chat-engine zip.
- **`.\package.ps1 -Version 1.2.1 -PictureEngineOnly`** for the picture-engine zip.
- **`.\package.ps1 -Version 1.2.1 -SlimOffline`** for the offline bundle.

The standard app package needs TalkBuddyOnline. The engine-only packages need the matching engine installed through the helper first. The slim offline bundle needs both engines installed and checks that the final zip fits GitHub's per-file upload limit.

Automated checks (they run TalkBuddy's windows headless, with stand-ins for the models):

```
dotnet run --project Tests/FeatureChecks/FeatureChecks.csproj
dotnet run --project Tests/MemoryChecks/MemoryChecks.csproj
dotnet run --project Tests/StreamingChecks/StreamingChecks.csproj
```

---

## Project Structure

```
Backends/         Chat engines behind one interface (built-in engine, LLamaSharp, Ollama, llama.cpp server)
Services/         Everything without a window: chat, pictures, video, voice, souls, tools, model detection
Views/            Windows: chat, Lightbox, Video Studio, Album, Souls, Settings, Help and more
Controls/         Reusable pieces: chat bubbles, the presence orb, icons
Helpers/          Small shared helpers: MP4 and AVI writing, animated frames, tool windows
Models/           Settings and saved records
ViewModels/       Chat bubble and journal state
Souls/            The built-in souls (.md files)
TalkBuddyOnline/  The online helper (its own project)
SoulForge/        A standalone soul generator (its own project)
Tests/            The automated checks
```

---

## Built On

TalkBuddy stands on a lot of open-source work, including llama.cpp, stable-diffusion.cpp, whisper.cpp, Kokoro, Avalonia UI, LLamaSharp, StableDiffusion.NET, Whisper.net, KokoroSharp, NAudio, SkiaSharp, PdfPig and the Open XML SDK. Full credits and licenses are in `THIRD-PARTY-NOTICES.txt` and the `Licenses` folder, and in the app under About, Open-source licenses.

Models you download aren't part of TalkBuddy. Each comes with its own license, shown on the page you download it from.

---

## License

MIT. See LICENSE.
