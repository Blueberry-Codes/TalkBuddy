using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

public partial class HowToWindow : Window
{
    private readonly Func<string, bool>? _useStarter;
    private record HelpEntry(string Title, string Body);

    private static readonly Dictionary<string, HelpEntry> _content = new()
    {
        ["Welcome to TalkBuddy"] = new("Welcome to TalkBuddy",
            """
            TalkBuddy is your personal AI assistant that runs completely on your own computer. Your conversations stay private and never leave your device. No account or internet required for chatting.

            Think of TalkBuddy like having a knowledgeable friend available any time of day. You can ask questions, get help writing letters or emails, explore ideas, learn about topics you're curious about, or just have a conversation.

            Everything you need is built in:
            • Chat with an AI using text. Just type and press Send.
            • Generate images from text descriptions using Image Studio
            • Customize the AI's personality with Souls
            • All your conversations are saved automatically

            To get started, pick a chat model from the dropdown at the top of the window, type a message in the box at the bottom, and click Send (or press Ctrl+Enter). The AI will start responding right away.

            If you're not sure where to begin, try asking it something simple like "Tell me a fun fact" or "Help me write a short birthday message."
            """),

        ["Retrying and Editing Messages"] = new("Retrying and Editing Messages",
            """
            Your messages have a Copy action underneath. Your most recent question also has Edit and Retry.

            • Retry asks the same question again, replacing its latest reply without adding a duplicate question. Text you've already typed for your next message is kept.
            • Edit opens a small editor on your latest question. Send edit replaces that question and its reply; Cancel leaves them unchanged. Your next-message draft is kept separately.
            • The latest assistant reply still has a Regenerate action. A failed or empty reply shows an explanation and a labelled Retry action too.

            If the model finishes without an answer or an operation fails, TalkBuddy keeps the question and shows what happened. These notices are saved with the conversation. An older saved question with no reply can also be retried after reopening it.

            While the model is working, a waiting indicator and elapsed seconds remain visible. Use Stop if you want to cancel. Retry becomes available after the model has stopped and released its resources; TalkBuddy does not start a second generation on top of one that is still stopping.

            You can open Image Studio just to browse options while chat is replying. Browsing does not load image models or pause chat. Generate and Enhance are available after chat finishes or stops; chat waits while an image operation or prompt enhancement uses the shared model/GPU. Changing the selected chat model keeps your current conversation; use New Chat for a fresh start.
            """),

        ["Optional Guided Chat"] = new("Optional Guided Chat",
            """
            The first-chat guide is completely optional. It never opens by itself and never blocks normal chat.

            To try it, click "Try a guided chat (optional)" above this Help window's topic list. Choose writing, explaining, or storytelling, then edit the sample message to suit you.

            "Use in chat" puts your message into the main chat box. It does not send anything. Choose a model if needed, edit the message again if you like, and press Send when you're ready.

            If you already have a draft or an answer is in progress, the guide keeps your current work and asks you to finish or clear it first. Close the guide whenever you like. You can open it again from Help at any time.
            """),

        ["Model Memory Guide"] = new("Model Memory Guide",
            """
            When you select a chat model in the model picker, a plain-English guide explains how comfortably it may run on your computer.

            • "Should run comfortably on your GPU" means the file size appears to leave room on a supported NVIDIA GPU.
            • "May fit across your NVIDIA GPUs" means Auto GPU mode may be able to share the model across them.
            • "Main-memory mode may be slower" means CPU mode is selected, or a supported NVIDIA GPU wasn't detected.
            • "A smaller model may be a better fit" means the model is large compared with your computer's main memory.

            This is a rough size guide, not a guarantee or a speed measurement. Other apps, context length, and the model itself affect memory use. CPU/GPU setting changes apply when you reload the model. Ollama and llama.cpp entries show a server note because the server may run on a different computer.

            Image Studio may pause the chat model to make room for images in Low VRAM mode. It reloads when you close Image Studio or send another chat message. The first reply after that can take longer while the model is put back in memory.
            """),

        ["Attaching Documents"] = new("Attaching Documents",
            """
            Click "📎 Attach" above the chat box, or drop documents into the chat area. Choose a PDF, a Word .docx file, or plain text such as .txt, .md, .csv, .json, .log, .xml, or .yaml. Older .doc files must be saved as .docx first.

            Ask a question after attaching, such as "When is the meeting?" or "Summarize the key points." Attachments work with all three chat backends. Agent Tools and a workspace folder are not required.

            The document list shows what is included:
            • Up to 3 documents can be attached to one conversation.
            • Each original file must be 20 MB or smaller.
            • Up to 8,000 characters of document text are included in total, in the order you add documents. Long documents show "First ... characters included." Ask about the included section, or attach a shorter extract to cover another section.
            • Scanned PDFs containing only images need text recognition (OCR) first. Password-protected, damaged, or overly complex documents may not be readable.

            Everything is read locally. A snapshot of the included text is saved with this conversation, so reopening it does not depend on the original file being in the same place. Chat exports list the document names and excerpt sizes.

            "Remove" stops including a document as a source for future replies. It does not erase earlier messages or facts already mentioned in the conversation. Starting a new chat clears the document list. Reopening an older chat restores that chat's own documents.

            While a document is being read, wait for it to finish or use Cancel reading before sending. Document editing is paused during a model reply. Very long chats may still exceed a model's context capacity; a shorter chat or document extract can help.
            """),

        ["What I Remember"] = new("What I Remember",
            """
            Memory is a small collection of notes you'd like TalkBuddy to keep across conversations and Souls. The notes stay on your computer.

            Click "📝 Memory" above the chat to see your saved notes. This button is available in Simplified mode too.

            To add a note:
            • Click "New note," write a short fact or preference, then click "Save note."
            • Or choose "Remember this" below an AI reply or from a message's right-click menu. If you selected some text in the message, that selection becomes the draft. Otherwise, the whole message becomes the draft. Edit it before saving.

            To change or remove a note, select it in the list. Edit the text and choose "Save note," or choose "Delete note." Save or discard a draft before selecting a different note.

            All saved notes share an 8,000-character limit. A message you save yourself can use the space available in that budget; it is not limited to 500 characters. The counter shows how much room is available for the current note, including space recovered when editing it. If it will not fit, shorten it or make room by deleting an old note. Notes written by the AI are kept short.

            How the AI uses these notes:
            With Agent Tools enabled and a workspace set in Settings, you can ask the AI to remember something or read your saved notes. Notes are not automatically added to every reply. Opening, editing, or deleting notes yourself does not require a loaded model or Agent Tools.

            If the AI saves a note while you're editing, TalkBuddy will ask you to reload the latest notes and keep your draft. Removing a saved note does not erase text already present in your conversations.
            """),

        ["Your First Chat"] = new("Your First Chat",
            """
            Step 1: Choose a model
            At the top of the window, click "Select Model ▼" and choose one from the list. If the list says "no model loaded," you'll need to add a model first. See "Choosing a Chat Model."

            Step 2: Type your message
            Click inside the large text box at the bottom of the screen and type what you'd like to say or ask. You can write as much or as little as you like.

            Step 3: Send it
            Press Ctrl+Enter, or click the "Send ▶" button on the right. The AI will start typing its response almost immediately.

            Step 4: Keep going
            You can keep typing follow-up messages. The AI remembers everything in the current conversation, so you can refer back to things you said earlier.

            Tips for better results:
            • Be specific. Instead of "Tell me about plants," try "What are the easiest indoor plants to keep alive?"
            • If the response isn't quite right, try rewording your question or adding more detail.
            • If the AI gets stuck or goes on too long, click "■ Stop" to interrupt it immediately.
            • You can click ↺ Regenerate to get a fresh answer to your last question without retyping it.
            """),

        ["Choosing a Chat Model"] = new("Choosing a Chat Model",
            """
            A "model" is the AI brain that powers TalkBuddy's conversations. Different models have different strengths; some are better at writing, others at answering questions, coding, or following instructions precisely.

            Models come as files you store on your computer. TalkBuddy looks for these in the folder you set in Settings → Models Folder.

            Common file format: .gguf
            This is the standard format for TalkBuddy. These files run directly without any extra setup.

            Model sizes:
            Models are described by their "parameter count," like 7B, 8B, 13B, or 32B. Larger numbers generally mean smarter answers, but also need more memory (RAM or GPU memory) and are slower.

            Good starting points:
            • 7B or 8B models: run well on most computers, fast responses
            • 13B models: better quality, need a bit more memory
            • 32B+ models: best quality, need a powerful computer or GPU

            How to get models:
            1. Click 🌐 Online Features in the sidebar to open the model downloader.
            2. Browse HuggingFace or Civitai, or paste a direct download URL.
            3. Once downloaded, click ⟳ in TalkBuddy's header to refresh the model list.

            If you're unsure which model to pick, start with a 7B or 8B GGUF model; they work well on almost any modern computer.
            """),

        ["Model Speed and Quantization"] = new("Model Speed and Quantization",
            """
            When you download a chat model, you'll often see letters and numbers in the filename like Q4_K_M or Q8_0. These describe the model's "quantization," which controls the tradeoff between speed, memory use, and quality.

            What quantization means in plain English:
            AI models are made up of billions of numbers. Quantization is how precisely those numbers are stored. Lower precision = smaller file, less memory, faster responses. Higher precision = larger file, more memory, slower but slightly smarter answers.

            Common quantization levels:
            • Q4_K_M: 4-bit, medium. The sweet spot for most people. Fast, uses less memory, quality is excellent for everyday use. This is what we recommend.
            • Q5_K_M: 5-bit, medium. Slightly better quality than Q4, a little slower and larger. Good if you have extra VRAM to spare.
            • Q6_K: 6-bit. Noticeably larger and slower, quality gains over Q5 are small. Usually not worth it.
            • Q8_0: 8-bit. Nearly full quality, but roughly twice as slow as Q4 and uses much more memory. Only worth it on very powerful machines.
            • IQ3 / IQ2: Very small, very fast, but quality drops significantly. Useful on low-memory computers only.

            Real-world speed difference:
            On the same computer with the same model, Q4_K_M can generate responses 2 to 3 times faster than Q8_0. That's a significant difference in how snappy the conversation feels.

            What to look for when downloading:
            When browsing models on HuggingFace or Civitai, look for filenames containing Q4_K_M or Q5_K_M. If you see multiple versions of the same model, pick one of those. Avoid Q8_0 unless you specifically need maximum quality and have a powerful GPU.

            Tips for slow responses:
            • If the AI feels sluggish, try downloading a Q4_K_M version of your current model instead of Q8.
            • Smaller models (7B or 8B) are always faster than larger ones (13B, 32B). A Q4_K_M 7B model will outperform a Q8_0 7B on almost any hardware.
            • Longer conversations get slower over time because the AI re-reads the whole conversation before each reply. Starting a new chat resets this.
            """),

        ["What is a Soul?"] = new("What is a Soul?",
            """
            A "soul" is a personality and set of instructions given to the AI at the start of every conversation. It shapes how the AI behaves, what it focuses on, and how it talks to you.

            For example:
            • The "TalkBuddy Default" soul makes the AI friendly and curious, a good all-rounder.
            • The "Gentle Guide" soul makes the AI patient, plain-English, and beginner-friendly. Great for everyday questions.
            • The "Code Buddy" soul focuses the AI on helping with programming.
            • The "Dungeon GM" soul turns the AI into a tabletop roleplaying game master.

            You can switch souls at any time by clicking "🧠 Select Soul ▼" in the header at the top of the window. Switching souls does NOT erase your conversation. The AI simply starts using the new personality from that point forward.

            TalkBuddy comes with 8 built-in souls, and you can create your own using Soul Forge, or browse and edit them in Soul Manager.

            Tip: If you're using TalkBuddy for everyday tasks and plain conversation, the "Gentle Guide" soul is designed specifically to be easy to understand and patient with beginners.
            """),

        ["Starting a New Conversation"] = new("Starting a New Conversation",
            """
            To start fresh, click "＋ New Chat" in the sidebar on the left, or press Ctrl+N.

            Your current conversation will be automatically saved before the new one starts. You can always find it again by clicking it in the conversation list. It will be there with the title from your first message.

            Each conversation is completely separate. The AI won't remember anything from a previous conversation unless you start your message with a reminder, like "Earlier we talked about..."

            Tip: Starting a new chat is also a good way to speed things up if the AI has gotten slow, since very long conversations use more memory.
            """),

        ["Your Conversation History"] = new("Your Conversation History",
            """
            Every conversation you have is automatically saved. You can see them in the sidebar on the left, listed from newest to oldest.

            To reopen a conversation: just click it in the list. Everything will be right where you left it.

            The title of each conversation comes from the first thing you said in it. If a title isn't helpful, right-click on it and choose "Rename" to give it a better name.

            To delete a conversation you no longer need: right-click it and choose "Delete."

            Search: Use the search box above the conversation list to find old chats by keyword. Just start typing and the list will filter instantly.

            When you open an old conversation, the header shows "📜" to let you know you're looking at a historical chat. You can still send new messages to continue it.
            """),

        ["Saving and Exporting Chats"] = new("Saving and Exporting Chats",
            """
            Automatic saving:
            Your conversations are saved automatically every time you send a message, when you switch to a new model, and when you close the app. You never need to remember to save.

            Exporting to a file:
            If you want to save a conversation as a file you can read in Notepad, Word, or share with someone else:

            1. Click "💾 Export Chat" in the sidebar on the left.
            2. Choose your file format:
               • Markdown (.md): great for keeping readable notes; opens in many apps
               • Plain text (.txt): works in any text editor, anywhere
            3. Choose where to save the file on your computer.
            4. Click Save.

            The exported file contains the full conversation, including who said what, ready to read or share.
            """),

        ["Copying Messages"] = new("Copying Messages",
            """
            Copy a single message:
            Right-click on any chat bubble (a message block in the conversation) and choose "📋 Copy message." The text is copied to your clipboard and you can paste it anywhere.

            Copy the entire conversation:
            Click the "📋 Copy All" button in the top-right corner of the chat area. This copies every message in the current conversation to your clipboard at once.

            Tip: Copying to clipboard is handy when you want to paste something the AI wrote into an email, document, or another app.
            """),

        ["Keyboard Shortcuts"] = new("Keyboard Shortcuts",
            """
            These shortcuts work anywhere in TalkBuddy:

            Ctrl + N          Start a new chat
            Ctrl + ,          Open Settings
            Ctrl + E          Export the current chat to a file
            Ctrl + I          Open Image Studio
            Escape            Stop the AI mid-response

            In the chat text box:
            Enter             Add a new line (does NOT send)
            Ctrl + Enter      Send your message

            Tip: If you accidentally press Enter and start a new line when you meant to send, just press Backspace to remove it, then use Ctrl+Enter to send.
            """),

        ["What Are Souls?"] = new("What Are Souls?",
            """
            Souls are personalities you can give to the AI to change how it behaves. Each soul is a set of instructions that tells the AI:
            • What kind of assistant it should be
            • How it should write and speak (formal, casual, playful, etc.)
            • What topics to focus on or be careful about
            • Its name, background, and attitude

            TalkBuddy comes with 8 built-in souls:
            • TalkBuddy Default: friendly, helpful all-rounder
            • Gentle Guide: patient and plain-English; great for beginners and everyday questions
            • Creative Writer: focused on storytelling and creative writing
            • Code Buddy: programming helper
            • Dungeon GM: tabletop roleplaying game master
            • Miss Fae: warm, direct, prose-first personality
            • Blank Slate: no personality, pure model response
            • Clyde: a fun procedurally generated personality

            You can also create your own souls using Soul Forge, or edit any soul (except built-ins) in Soul Manager.

            Think of souls like giving the AI a job description before you start talking. The right soul can make the AI much more useful for whatever you're trying to do.
            """),

        ["Switching Souls"] = new("Switching Souls",
            """
            To switch to a different soul, click "🧠 Select Soul ▼" in the header at the top of the window.

            A picker window will appear showing:
            • ⭐ Your favorite souls at the top (for quick access)
            • ▶ A marker next to the currently active soul
            • All available souls listed below
            • A search box at the top to find a soul by name

            Click any soul to switch to it right away. The AI will use that soul's personality for all messages from that point forward.

            Your conversation history is NOT deleted when you switch souls. The AI just starts behaving differently from the next message.

            To mark a soul as a favorite (so it appears at the top of the list): click the ☆ star icon next to it. Click it again to unfavorite.
            """),

        ["Soul Manager"] = new("Soul Manager",
            """
            The Soul Manager lets you view, edit, organize, and create soul personalities.

            Open it with "📚 Soul Manager" in the sidebar on the left.

            What you can do in Soul Manager:
            • Browse all your souls, both built-in and any custom ones you've created
            • Edit a soul's name, description, author, and instructions
            • ⭐ Mark souls as favorites
            • Import a soul from a .md file someone shared with you
            • Delete custom souls you no longer want
            • Set a soul as your active soul right from the manager window

            Note on built-in souls: The 8 souls that come with TalkBuddy are protected. You can't overwrite them. If you edit a built-in soul and save it, TalkBuddy saves it as a new copy under a new name, so the original is always safe.
            """),

        ["Creating Souls with Soul Forge"] = new("Creating Souls with Soul Forge",
            """
            Soul Forge is TalkBuddy's soul creator, a creative tool for making your own AI personalities. Open it with "🔥 Soul Forge" in the sidebar.

            Name Generator:
            Pick a genre (Fantasy, Kawaii, Cyberpunk, Goth, Vampire, and more) and click the generate button to create a unique name by blending two name styles together.

            Soul Builder:
            Build the personality by choosing from menus:
            • Archetype: the core role (Hero, Mentor, Trickster, Healer, Cheerleader, etc.)
            • Tone: how the soul communicates (Warm, Playful, Serious, Mysterious, Sarcastic, etc.)
            • Domain: what the soul specializes in
            • Quirks: fun personality traits that add flavor

            Click ⟳ next to any field to randomize just that part, or click "Roll All" to generate a completely random soul in one go.

            Test it out:
            Click "Test" to send this soul to your main chat window so you can try talking with it. If you don't like it, click "Discard." If you love it, click "Save" to keep it permanently.

            Your last 20 generated souls are saved automatically, so you can always go back to one you liked.
            """),

        ["Binding a Soul to a Model"] = new("Binding a Soul to a Model",
            """
            Some AI models work best with specific personalities. You can pin a soul to a model so TalkBuddy automatically switches to the right model whenever you pick that soul.

            How to create a binding:
            1. Select the soul you want to bind (using the Soul Picker or Soul Manager).
            2. Select the model you want to pair it with (using the Model Picker in the header).
            3. Click the 📌 button in the header (next to the Soul Picker button).
            4. The binding is saved. You'll see the model name appear below the soul name.

            Once bound: every time you pick that soul, TalkBuddy automatically loads the paired model. You don't have to remember which model goes with which soul.

            To remove a binding: with the soul active, click the 📌 button again to unpin it.
            """),

        ["What is Image Studio?"] = new("What is Image Studio?",
            """
            Image Studio is TalkBuddy's built-in image generator. You describe what you want to see in words, and it creates a picture.

            Open it with "🎨 Image Studio" in the sidebar, or press Ctrl+I.

            Examples of what you can create:
            • "A cozy autumn cabin with warm lights glowing through the windows"
            • "A watercolor painting of a cat sitting in a sunny garden"
            • "A realistic photo of a mountain lake at sunrise"

            Image Studio works completely offline. It runs the image generation directly on your computer. No internet connection needed, and nothing is sent anywhere.

            What you'll need:
            Image Studio needs a separate "image model" file, different from the chat models used for conversation. These are large files (usually 2 to 10 GB) in .safetensors format. See "Loading an Image Model" to get started.

            Note: Generating images can take anywhere from a few seconds to a few minutes depending on your computer's speed. A graphics card (GPU) makes a very big difference.
            """),

        ["Loading an Image Model"] = new("Loading an Image Model",
            """
            Before you can generate images, you need to load an image model.

            Step 1: Get an image model file
            Image models are large files (2 to 10 GB) in .safetensors or .ckpt format. You can download them from civitai.com or using TalkBuddy's model downloader (🌐 Online Features → Model Downloader).

            Popular starting points:
            • Stable Diffusion 1.5: classic, works on most computers
            • SDXL: higher quality, needs more memory
            • Pony Diffusion / Illustrious: great for artistic styles

            Step 2: Tell TalkBuddy where your models are
            Go to ⚙ Settings → Image Generation → Image Models Folder and click Browse to select the folder where you saved your model files.

            Step 3: Select the model in Image Studio
            Open Image Studio. Click the model picker button at the top and choose your model from the list. The first time you load a model it may take a minute.

            If Image Studio shows a warning about missing files (VAE, encoders), see "What Are VAEs?" for guidance.
            """),

        ["Generating Your First Image"] = new("Generating Your First Image",
            """
            Once you have a model loaded in Image Studio, here's how to create your first image:

            1. Make sure a model is selected using the button at the top of Image Studio.

            2. In the Prompt box, describe what you want:
               "a cozy log cabin in the snow, warm golden light in the windows, pine trees, photorealistic"

            3. In the Negative Prompt box (below the main prompt), describe what you DON'T want:
               "blurry, dark, low quality, watermark"
               (This is optional but helps a lot)

            4. Click "Generate ▶" and wait. A progress bar shows how far along the generation is.

            5. Your image appears on the right side when it's done. Click "💾 Save" to save it to your computer.

            Tips for better images:
            • More descriptive prompts generally give better results. Add details about lighting, style, mood, and setting.
            • The Steps setting (in Advanced) controls quality vs. speed. 20 steps is a good default.
            • CFG Scale controls how closely the AI follows your prompt. 7 is a good starting value.
            • If you don't like the result, click Generate again; you'll get a different image each time (unless you set a specific Seed).
            """),

        ["Aspect Ratios and Image Size"] = new("Aspect Ratios and Image Size",
            """
            The Width and Height settings control the shape and resolution of your generated image. Getting this right matters: generating a portrait at a landscape size tends to produce awkward results, because the model wasn't trained on that shape.

            Aspect ratio preset buttons:
            Image Studio has a row of preset buttons just above the Width, Height, and Steps fields. Click any of them to set the right dimensions instantly.

            Square (512x512) — the classic size, works with almost all models. Good default when you're not sure.
            Portrait (512x768) — taller than wide. Great for character art, people, single subjects.
            Landscape (768x512) — wider than tall. Great for scenery, environments, wide shots.
            Widescreen (896x512) — cinematic look, close to 16:9. Use for movie-style scenes.
            SDXL (1024x1024) — the native size for SDXL models and FLUX. Use these models at this size for best results.

            A note on resolution and speed:
            Larger images take longer to generate. 1024x1024 can take 4 times as long as 512x512. If you're experimenting with a new model or prompt, start at a smaller size to iterate quickly, then switch to your final size when you're happy with the result.

            Low VRAM warning:
            If your computer doesn't have much GPU memory, very large image sizes may run out of memory. If that happens, reduce the size or turn on "Low VRAM" mode in Image Studio's header.
            """),

        ["Enhancing Your Prompt"] = new("Enhancing Your Prompt",
            """
            The "Enhance" button in the Image Studio prompt toolbar uses your loaded chat model to automatically improve and expand your image prompt.

            How it works:
            You type a short description of what you want, then click "Enhance." The chat model rewrites your prompt with richer visual details: lighting, mood, style, materials, composition. The improved prompt replaces what you typed, ready to generate.

            Example:
            You type: "a woman in a forest"
            After enhancement: "a woman standing in a misty ancient forest, soft dappled morning light filtering through towering oak trees, photorealistic, volumetric lighting, detailed foliage, cinematic composition"

            How to use it:
            1. Type your prompt idea in the Prompt box.
            2. Click the "Enhance" button in the row of buttons above the Prompt box.
            3. Wait a moment while the chat model rewrites it. The status bar shows when it's done.
            4. Review the result. Edit it further if you like, then click Generate.

            After enhancing, you can click "Save" to save the improved prompt to your Prompt Library so you can reuse it later.

            Requirements:
            Enhance only works when a chat model is loaded. If you see "Chat model not loaded" when you click it, go back to the main window and load a chat model first. Any chat model works, but smaller, faster models (like Qwen 3.6B or Phi-4 Mini) are especially good for this since you just need a quick text rewrite, not a long conversation.

            Note: do not send chat messages from the main window while an enhancement is running.
            """),

        ["Reproducing Images with Seeds"] = new("Reproducing Images with Seeds",
            """
            Every image you generate is created using a "seed," which is a number that controls the randomness. The same prompt, settings, and seed will always produce the same image.

            The seed display:
            After each successful generation, Image Studio shows the seed used just below the status line. If you used a random seed (-1), it tells you the image was random. If you used a specific seed, it shows you the exact number.

            Why this matters:
            If you generate an image you really like and want to tweak it (different lighting, slight prompt change), you can lock in that seed so the AI starts from the same point. Without the seed, small changes to the prompt can produce a completely different image.

            How to lock a seed:
            1. Generate an image you like.
            2. Open the "Advanced Settings" panel.
            3. In the Seed field, type the number that was shown after your generation.
            4. Now you can tweak the prompt and regenerate. The result will be a variation on the same base image rather than something completely new.
            5. Set Seed back to -1 when you want random results again.

            Tip: Random seeds are great for exploring. Fixed seeds are great for refining. Switch between them as needed.
            """),

        ["Saving Your Images"] = new("Saving Your Images",
            """
            After generating an image, click the "Save" button to save it to your computer. TalkBuddy will ask you where to save it. Images are saved as PNG files (high quality, no compression loss).

            Auto-save folder:
            If you generate a lot of images and want them saved automatically without clicking Save each time, you can set an auto-save folder in Settings → Image Generation. Every generated image will be saved there automatically.

            The generated images panel on the right side of Image Studio shows your recent generations for the current session. Click any of them to see the full image again before saving.
            """),

        ["What Are LoRAs?"] = new("What Are LoRAs?",
            """
            LoRA stands for "Low-Rank Adaptation." In plain English: LoRAs are small add-on files that teach your image model a specific style, look, or subject, without replacing the whole model.

            Think of the main model as a general-purpose artist, and a LoRA as a style reference or training guide you hand them. "Draw everything in this specific watercolor style" or "Always draw this character."

            Examples of what LoRAs can do:
            • Make images look like watercolor paintings or pencil sketches
            • Add a specific art style (anime, oil painting, pixel art)
            • Make a particular character or object appear consistently
            • Improve how the model draws hands or faces

            How to use LoRAs in TalkBuddy:
            1. Put your LoRA .safetensors files in the LoRA folder (Settings → Image Generation → LoRA Models Folder).
            2. In Image Studio, click "🎨 LoRAs" to open the LoRA picker.
            3. Select which LoRAs to apply and set their strength (weight). 0.5 = subtle, 1.0 = full effect.
            4. Generate your image. The LoRA effect is applied automatically.

            LoRAs can be stacked (use multiple at once), though using too many or too high a weight can make images look strange.
            """),

        ["What Are VAEs?"] = new("What Are VAEs?",
            """
            VAE stands for "Variational AutoEncoder." It's a technical component that affects the final color and sharpness of your generated images.

            In plain English: the VAE is the part that "develops" your image at the end, like a photo developing process. A better VAE means richer colors, sharper details, and less graininess.

            Do you need one?
            Most modern models (SDXL, FLUX, Pony, Illustrious) have a VAE built in. You don't need to do anything. Older SD 1.5 models sometimes benefit from an external VAE.

            Signs you might need a VAE:
            • Images look washed out or desaturated
            • Colors look muddy or faded
            • Fine details look blurry even at high steps

            How to use a VAE:
            1. Download a VAE file (for SD 1.5, try "vae-ft-mse-840000-ema-pruned.safetensors").
            2. Put it in your VAE folder (Settings → Image Generation → VAE Models Folder).
            3. In Image Studio's Advanced panel, select it from the VAE dropdown.

            If you're not having any image quality issues, you probably don't need to worry about VAEs at all.
            """),

        ["Changing the Theme"] = new("Changing the Theme",
            """
            TalkBuddy has 7 color themes to choose from. To change themes:

            1. Click ⚙ Settings in the top-right corner.
            2. Scroll down to UI / Accessibility → Theme.
            3. Click the dropdown and pick a theme.
            4. The theme changes instantly so you can preview it.
            5. Click Save to keep it.

            Available themes:
            🌑 Dark           Default dark mode, easy on the eyes in low light
            🍌 Banana         Light theme with lime green accents
            💎 Boujee         Navy blue with rose gold accents, elegant
            ⚡ Cyberpunk      Neon colors on a dark background, energetic
            👑 Opulent        Deep purple with gold accents, rich and warm
            🔆 High Contrast  Pure black, white, and yellow, best for visibility
            🔮 Obsidian       Matte graphite with antique gold, sophisticated

            Accessibility tip: If you have difficulty reading text on screen, try the "High Contrast" theme. It uses the strongest possible contrast between text and background, meeting accessibility standards for readability.
            """),

        ["Text Size and Accessibility"] = new("Text Size and Accessibility",
            """
            To make the chat text larger or smaller:

            1. Click ⚙ Settings in the top-right corner.
            2. Scroll to UI / Accessibility → Chat Text Size.
            3. Click Small, Medium, or Large.
            4. The change takes effect immediately, so you can see it live.
            5. Click Save to keep it.

            Size guide:
            • Small (12pt): more text fits on screen; good for smaller monitors
            • Medium (14pt): balanced; works well for most people
            • Large (18pt): easiest to read; recommended if you find the default hard on your eyes

            Additional accessibility tips:
            • Use the High Contrast theme for maximum text visibility (see "Changing the Theme").
            • Use Simplified Mode to remove the sidebar and focus on just the conversation (see "Simplified Mode").
            • The Gentle Guide soul speaks in plain, simple language. Great for everyday conversations.
            """),

        ["Simplified Mode"] = new("Simplified Mode",
            """
            Simplified Mode hides the sidebar and the model picker to give you a clean, distraction-free chat window. It's perfect if you just want to chat without managing settings.

            To turn Simplified Mode on:
            Click "⊟ Simplify" in the top-right corner of the header.

            To turn it off:
            Click "⊞ Full View" in the same spot (the button changes its label when in simplified mode).

            In Simplified Mode:
            • The sidebar (conversation list, buttons) is hidden
            • The model picker in the header is hidden
            • You can still chat, stop responses, and regenerate
            • Settings are still accessible via the ⚙ Settings button

            The setting is remembered. TalkBuddy will open in whichever mode you were in last time.

            Tip: This mode is great for sharing TalkBuddy with someone who doesn't need all the controls. Just a clean, simple chat window.
            """),

        ["Offline vs. Online Mode"] = new("Offline vs. Online Mode",
            """
            TalkBuddy is designed to work fully offline. The core chat and image generation features don't need an internet connection at all.

            The 🌐 Online Features button in the sidebar opens a separate companion app (TalkBuddy Online) that handles things that do need the internet:
            • Downloading new AI models
            • Setting up Ollama (an optional AI server)
            • Checking for TalkBuddy updates (coming soon)

            If you want to ensure TalkBuddy is fully offline with no network buttons:
            1. Go to ⚙ Settings → Online Features.
            2. Check "Offline mode: hide the 🌐 Online Features button."
            3. Click Save.

            The Online Features button will disappear. All core chat and image features continue to work normally.

            To undo this: go back to Settings and uncheck the same box.
            """),

        ["Model Won't Load"] = new("Model Won't Load",
            """
            If TalkBuddy shows an error when loading a model, here are the most common causes and fixes:

            1. Not enough memory
            AI models need RAM (system memory) or GPU memory (VRAM). If you see an "out of memory" error:
            → Try a smaller model (e.g., 7B instead of 13B)
            → Go to Settings → GPU Mode and switch to CPU Only (uses system RAM instead of GPU)

            2. Wrong file type
            TalkBuddy's chat models must be .gguf files. If your file ends in .safetensors or .bin, it may be an image model, not a chat model.
            → Image models go in Image Studio, not the main chat

            3. Corrupted download
            If the model file was interrupted during download, it may be broken.
            → Delete the file and re-download it

            4. File was moved or renamed
            TalkBuddy remembers the last model path. If you moved the file, it can't find it.
            → Click ⟳ Refresh in the header to re-scan for models
            → Go to Settings and check that the Models Folder is correct

            5. CUDA / GPU driver error
            An outdated graphics card driver can cause loading failures.
            → Try switching to CPU Only mode in Settings as a temporary fix
            → Update your GPU drivers if possible

            Still having trouble? Run the Dependency Check: go to ⚙ Settings → Diagnostics → Run Dependency Check. It will scan for common problems and show what's missing.
            """),

        ["App Feels Slow or Stuck"] = new("App Feels Slow or Stuck",
            """
            If TalkBuddy is responding very slowly:

            The model may be too large for your hardware
            → Try switching to a smaller model (7B responds faster than 13B or 32B)
            → Go to Settings → GPU Mode → Full GPU (a graphics card is 5 to 10x faster than CPU for AI)

            The conversation has gotten very long
            → Very long chats use more memory and slow down responses
            → Start a new chat with Ctrl+N. Your old chat is saved and still accessible in the sidebar.

            If TalkBuddy appears completely frozen:
            → Click "■ Stop" to interrupt the current response
            → Wait up to 30 seconds. It may just be loading a large model for the first time.
            → If nothing happens after a minute, you can close and reopen TalkBuddy. Your conversations are automatically saved.

            Image generation is slow:
            → Make sure GPU mode is enabled (Settings → GPU Mode)
            → Reduce image size. 512x512 generates much faster than 1024x1024.
            → Reduce Steps. 15 to 20 steps is usually enough for a first look.

            If the app won't respond at all:
            → Close TalkBuddy from the Windows taskbar (right-click → Close window)
            → Reopen it. Everything will be exactly where you left it.
            """),

        ["Image Generation Failed"] = new("Image Generation Failed",
            """
            If image generation produces an error or a blank/corrupted image:

            Image Studio shows a warning banner
            → Read the warning. It usually tells you exactly what's missing (a VAE file, an encoder, etc.)
            → See "What Are VAEs?" for guidance on VAE files

            Not enough GPU memory (VRAM)
            → In Image Studio's Advanced panel, look for "Low VRAM Mode" and enable it
            → Reduce the image size. 512x512 uses much less memory than 1024x1024.
            → Reduce the Steps count

            Wrong model type
            → Some modern models (like FLUX or Z-Image) need extra files alongside the main model
            → Image Studio shows a colored banner listing exactly what each model needs
            → Download the required VAE or encoder files and point TalkBuddy to them in Settings

            Image is pure white or looks corrupted
            → This usually means the model needs a VAE file that isn't loaded
            → See "What Are VAEs?" for how to fix this

            Check the log file
            → TalkBuddy writes detailed error information to: %AppData%\TalkBuddy\imagegen.log
            → You can open this in Notepad to see the exact error message
            → (Type %AppData%\TalkBuddy in the Windows File Explorer address bar to get there)
            """),

        ["llama.cpp Server with GPU"] = new("llama.cpp Server with GPU",
            """
            If you set up a llama.cpp server using the auto-installer in TalkBuddy Online, GPU support should work out of the box. If you installed it manually, there is one common issue.

            The problem: llama-server.exe cannot find the CUDA libraries.
            The llama.cpp server needs several NVIDIA CUDA files to be in the same folder as llama-server.exe. If they are missing, the server will run on CPU even if you have a GPU.

            The files it needs (exact names vary by CUDA version):
            • cudart64_12.dll (or cudart64_11.dll)
            • cublas64_12.dll
            • cublasLt64_12.dll

            Where to find these files:
            These DLL files come with your NVIDIA GPU driver installation. You can find them in:
              C:\Windows\System32\
            or inside your CUDA toolkit folder if you have it installed:
              C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA\vXX.X\bin\

            How to fix it:
            1. Find the three DLL files listed above on your computer (use Windows Search or look in System32).
            2. Copy them into the same folder as llama-server.exe.
               If you used the auto-installer, that folder is: %AppData%\TalkBuddy\Tools\llama.cpp\
            3. Restart the llama.cpp server from TalkBuddy Online.
            4. In the server setup window, set "GPU Layers" to a number greater than 0 (try 20 to start).

            How to check if it worked:
            In TalkBuddy Online, the llama.cpp setup window shows a live log. After starting the server, look for a line mentioning "CUDA" or "GPU" in the log. If you see "ggml_cuda_init" the GPU is being used. If you only see CPU references, the DLLs are still missing.

            Tip: The auto-installer downloads the correct CUDA DLLs alongside llama-server.exe. If you use it, you should not need to do any of this manually.
            """),

        ["My Chat History is Empty"] = new("My Chat History is Empty",
            """
            If your saved conversations aren't showing up in the sidebar:

            Check if the sidebar is visible
            → If you're in Simplified Mode, the sidebar is hidden. Click "⊞ Full View" in the header to bring it back.

            Check the search box
            → If there's text in the search box above the conversation list, it filters what's shown. Clear it out and all conversations should reappear.

            Check if conversations were saved
            → Your conversations are stored as files in: %AppData%\TalkBuddy\Conversations\
            → You can check this folder by typing it into Windows File Explorer's address bar
            → If you see .json files there, TalkBuddy just isn't displaying them. Try closing and reopening the app.

            If the folder is empty
            → Conversations may not have saved if TalkBuddy was closed unexpectedly (e.g., computer shut down abruptly)
            → New conversations going forward will save normally

            If nothing helps
            → Try running the Dependency Check: ⚙ Settings → Diagnostics → Run Dependency Check
            → This scans for common problems that might prevent saving
            """),

        ["Getting More Help"] = new("Getting More Help",
            """
            If something isn't working and you can't find the answer in this guide:

            Run the Dependency Check
            Go to ⚙ Settings → Diagnostics → Run Dependency Check.
            This scans your system for common problems: missing components, models not found, backend issues, and tells you what to fix.

            Check the log files
            TalkBuddy writes detailed logs to: %AppData%\TalkBuddy\
            • imagegen.log: detailed image generation errors
            You can open these files in Notepad to see what went wrong.

            To navigate to this folder:
            Open File Explorer, click in the address bar at the top, type %AppData%\TalkBuddy and press Enter.

            Restart TalkBuddy
            If something behaves unexpectedly, closing and reopening TalkBuddy fixes a surprising number of issues. Your settings and conversations are always saved.

            Ask someone for help
            If you know someone comfortable with computers, showing them the log file at %AppData%\TalkBuddy\imagegen.log is the fastest way to get specific help. It contains the exact error message that explains what went wrong.
            """),

        ["What Are Agent Tools?"] = new("What Are Agent Tools?",
            """
            Agent Tools let the AI read, create, and edit files in a folder on your computer. Instead of just answering questions in the chat, the AI can actually do things. It can write notes, organize files, build documents, all without you having to copy and paste anything.

            Examples of what you can ask:
            • "What files are in my workspace?"
            • "Create a shopping list called groceries.txt"
            • "Read my notes.txt and give me a summary"
            • "Write a poem about autumn and save it as poem.txt"
            • "Read recipe.txt and rewrite it with the steps numbered"

            How it works:
            When Agent Tools are enabled, the AI thinks through your request step by step. You'll see small activity messages appear in the chat showing what it's doing. For example "Reading notes.txt" or "Saving summary.txt," before it gives you its final response.

            All files stay inside your workspace folder. The AI cannot touch anything outside of it. Your other files, photos, and documents are completely safe.

            Backend notes:
            Agent Tools work with all three backends, but in slightly different ways. Ollama and llama.cpp use the model's native tool-calling ability (the most reliable). LLamaSharp (local GGUF) uses a prompt-based approach that works well with instruction-following models like Qwen or Mistral. If your LLamaSharp model produces odd output with tools enabled, try a different model or switch to Ollama.
            """),

        ["Setting Up Agent Tools"] = new("Setting Up Agent Tools",
            """
            Agent Tools work with all backends. You just need to turn them on and choose a workspace folder.

            Step 1: Open Settings
            Click ⚙ Settings in the top-right corner.

            Step 2: Find the Agent Tools section
            Scroll down to "Agent Tools."

            Step 3: Enable Agent Tools
            Check the box next to "Enable Agent Tools."

            Shortcut: you can also toggle Agent Tools on and off at any time using the "Tools" button in the main window header (top-right, next to Simplify). It lights up when tools are active, so you can always see at a glance whether they are on.

            Step 4: Choose a workspace folder
            Click "Browse" and pick a folder on your computer. This is the only folder the AI will be able to see or change. A good choice is a dedicated folder like "AI Workspace" on your Desktop.

            Step 5: (Optional) Enable write confirmation
            If you check "Confirm before writing files," TalkBuddy will ask you to approve every file the AI wants to create or change. Recommended for beginners; it gives you full control.

            Step 6: Save
            Click Save. You're ready to go.

            After setup: open a chat and try asking "what files are in my workspace?" to test it. You should see activity badges appear above the AI's response showing what it's doing.

            Tip: Ollama and llama.cpp give the most reliable tool results because they use the model's built-in tool-calling support. LLamaSharp also works, but results depend on how well your chosen model follows instructions. Qwen and Mistral models work particularly well.
            """),

        ["Downloading New Models"] = new("Downloading New Models",
            """
            Click 🌐 Online Features in the sidebar to open the TalkBuddy Online companion. If this button isn't visible, go to ⚙ Settings → Online Features and uncheck "Offline mode."

            Two ways to download models:

            Browse (recommended for beginners):
            Click "🔍 Browse" to open a built-in browser that's restricted to safe model sites (HuggingFace and Civitai). Find a model you want, click download, and TalkBuddy handles the rest.

            URL download:
            If you already have a direct download link, click "⬇ URL," paste it in, and click Download. TalkBuddy shows you the progress, speed, and estimated time remaining.

            What happens after downloading:
            • Chat models (.gguf files) go to your Models Folder. Click ⟳ Refresh in TalkBuddy's header to pick them up.
            • Image models (.safetensors files) go to your Image Models Folder. They appear in Image Studio's model picker.

            Tips:
            • Chat models: look for files ending in .gguf, usually labeled Q4_K_M or Q5_K_M (good balance of quality and speed)
            • Image models: look for .safetensors files on Civitai. Filter by "Checkpoint" type.
            """),

        ["Setting Up Ollama"] = new("Setting Up Ollama",
            """
            Ollama is a free, optional program that makes it easy to run AI models on your computer. It's an alternative way to run chat models in TalkBuddy; some people prefer it because it manages models for you automatically.

            Open TalkBuddy Online (🌐 button) and click "Ollama Setup."

            What the setup does:
            1. Checks whether Ollama is already installed on your computer
            2. Gives you a link to install it if it isn't (it's free and installs like any normal program)
            3. Starts the Ollama server if it isn't running already
            4. Lets you download starter models with one click:
               • Mistral 7B: solid all-purpose model
               • Qwen 2.5 (3B or 7B): fast and capable
               • Phi-4-mini: small and efficient

            Once Ollama is set up:
            1. Go to TalkBuddy's ⚙ Settings → External Server
            2. Select "Ollama"
            3. Click Save

            TalkBuddy will now send your chats through Ollama instead of loading model files directly. Both approaches work the same way from your perspective.
            """),

        ["What is Offline Mode?"] = new("What is Offline Mode?",
            """
            Offline Mode hides the 🌐 Online Features button entirely, keeping TalkBuddy's interface fully offline-focused.

            Why use it?
            • You want to be certain no internet features are accessible
            • You're on a restricted network
            • You prefer a simpler interface without the online features button
            • You're sharing TalkBuddy with someone who shouldn't access internet features

            How to enable Offline Mode:
            1. Go to ⚙ Settings → Online Features
            2. Check "Offline mode: hide the 🌐 Online Features button"
            3. Click Save

            The 🌐 button will disappear from the sidebar.

            Important: Offline Mode only hides the button. It doesn't block anything at the network level. All core chat and image generation features work exactly the same whether Offline Mode is on or off. The only thing that changes is whether the Online Features button is visible.

            To turn Offline Mode off: go back to Settings → Online Features and uncheck the box.
            """),
    };

    public HowToWindow() : this(null) { }

    public HowToWindow(Func<string, bool>? useStarter)
    {
        _useStarter = useStarter;
        InitializeComponent();
    }

    private async void GuidedChatBtn_Click(object? sender, RoutedEventArgs e) =>
        await new GuidedChatWindow(_useStarter).ShowDialog(this);

    private void HelpTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (HelpTree.SelectedItem is not TreeViewItem item) return;
        if (item.ItemCount > 0) return; // category, just expand/collapse, don't show content

        var key = item.Header?.ToString() ?? "";
        if (_content.TryGetValue(key, out var entry))
        {
            ContentTitle.Text = entry.Title;
            ContentBody.Text  = entry.Body.Trim();
        }
    }
}
