using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

/// <summary>
/// The How-To guide. Topic names in HowToWindow.axaml must match the keys below exactly.
/// Rewritten 2026-11-25 for the Hearth screens: the Lightbox, /picture, Bring to life, the engines,
/// automatic conversation memory and the Souls window. Keep labels in quotes identical to the app's own.
/// </summary>
public partial class HowToWindow : Window
{
    private readonly Func<string, bool>? _useStarter;
    private record HelpEntry(string Title, string Body);

    private static readonly Dictionary<string, HelpEntry> _content = new()
    {
        // ── Getting started ─────────────────────────────────────────────────

        ["Welcome to TalkBuddy"] = new("Welcome to TalkBuddy",
            """
            TalkBuddy is a companion that lives entirely on your own computer. You can talk with it, ask it questions, get help writing, and make pictures, all without an account and without anything leaving your computer.

            TalkBuddy itself has no internet connection at all. The little "Private" mark in the window says so. Only the separate online helper can download things, and only when you open it.

            What you can do:
            • Chat by typing. Replies appear as they are written.
            • Give TalkBuddy a personality, called a soul.
            • Make and change pictures in the Lightbox, or right in the chat with /picture.
            • Turn a picture into a short moving clip with Bring to life, or make clips from words or pictures in the Video Studio.
            • Attach documents and ask about them.
            • Everything is saved automatically in your journal.

            To start, you need one model file: the "brain" TalkBuddy thinks with. If you don't have one yet, the empty chat screen offers to get one for you. See "Getting a Model."
            """),

        ["Your First Chat"] = new("Your First Chat",
            """
            1. Make sure a model is chosen
            The name under "Talking with" at the top shows who you're talking with and which model they use. If it says "Choose a model to start talking," click it and choose one.

            2. Type your message
            Click the box at the bottom ("Say something, or type / for commands") and write what you'd like. On an empty chat you can also click one of the starters, like "Tell me what you can do."

            3. Send it
            Press Enter, or click the send arrow. For a new line without sending, press Shift+Enter.

            4. Keep going
            TalkBuddy remembers everything said in this conversation, so you can refer back to earlier messages.

            Tips:
            • Be specific. "What are the easiest indoor plants to keep alive?" works better than "Tell me about plants."
            • To interrupt a long reply, click Stop or press Esc.
            • Not happy with an answer? Click "try again" under it for a fresh one.
            """),

        ["Getting a Model"] = new("Getting a Model",
            """
            A model is one file (it ends in .gguf) that TalkBuddy thinks with. When TalkBuddy can't find one, the empty chat screen shows "Before we can talk, I need a model" with three choices:

            • "Get a model for me" opens TalkBuddy's online helper at its starter list: a handful of good models, each marked by how well it fits your computer, with one Download button each. TalkBuddy itself never goes online; the helper does the downloading.
            • "I already have a model file" lets you pick a .gguf file you already have. It stays where it is; TalkBuddy remembers its folder.
            • "Not now" closes the card. It comes back whenever there's still no model.

            When a download finishes, TalkBuddy notices the new file by itself and offers to start with it.

            Where models live: Settings, Chat, "Main models folder," plus any folders under "Also look in." Models that come in several parts (name-00001-of-00003.gguf) are listed once; keep all the parts together in one folder.
            """),

        ["Choosing a Chat Model"] = new("Choosing a Chat Model",
            """
            Click the model name at the top (or type /model) to open the model picker. Search by name, star the ones you use most so they stay at the top, and click "Use this model."

            Each model shows how it fits your graphics card:
            • Fits: the whole model sits on your graphics card. Fastest.
            • Tight: it just fits. It should work, but other programs using the card can push it out.
            • Shared: part of it runs from your computer's main memory. It works, just slower.
            • Too big: it won't fit in your graphics card and memory together.
            • Experts: a "mixture of experts" model. Only a small part of it works on each word, so it stays fairly quick even when it's Shared.

            Choosing a different model keeps your conversation. Use New conversation for a fresh start.

            Not sure where to begin? The online helper's starter list suggests models for your computer. A 4B to 8B model suits almost any computer; 12B to 14B models are smarter and want a graphics card with 12 GB or more.
            """),

        ["Model Sizes and Speed"] = new("Model Sizes and Speed",
            """
            Model names describe their size and how tightly they are packed.

            The size ("B" means billions of parameters):
            • 1B to 4B: quick on any computer, good for simple chats.
            • 7B to 9B: a good balance for everyday use.
            • 12B to 14B: noticeably smarter, best with a 12 GB graphics card.
            • 27B and up: the smartest, and slower unless you have a large graphics card.

            The packing (letters like Q4_K_M in the file name):
            • Q4_K_M: the sweet spot. Small, fast, and still very good.
            • Q5_K_M or Q6_K: a little better and a little bigger.
            • Q8_0: nearly full quality, about twice the size of Q4.
            • IQ2 or IQ3: very small, for low-memory computers; quality drops.

            What makes replies fast:
            • The whole model on the graphics card ("Fits" in the model picker) is fastest by far.
            • A smaller packing of the same model is faster than a bigger one.
            • The built-in engine keeps the conversation in memory between replies, so long chats stay quick.
            • Without a graphics card, Q4_0 or IQ4_NL files often run fastest on the processor. Turning on your memory's speed profile (often called XMP or EXPO in the computer's setup screen) helps too.
            """),

        ["What is a Soul?"] = new("What is a Soul?",
            """
            A soul is the personality TalkBuddy talks with: how it speaks, what it cares about, even its name. It's given to the model at the start of every conversation.

            A few that come with TalkBuddy:
            • TalkBuddy Default: friendly, curious and honest.
            • Gentle Guide: patient and plain-spoken, made for anyone new to AI.
            • Creative Writer: leans into stories, imagery and voice.
            • Dungeon GM: a game master who stays in character.

            Switch souls any time. Your conversation stays; only the personality changes from the next reply. You can also forge souls of your own. See the Souls topics.
            """),

        ["Optional Guided Chat"] = new("Optional Guided Chat",
            """
            The guided chat is completely optional. It never opens by itself and never blocks normal chat.

            To try it, click "Try a guided chat (optional)" above this window's topic list. Choose writing, explaining or storytelling, then edit the sample message to suit you.

            "Use in chat" puts your message into the chat box. It doesn't send anything. Edit it again if you like and press Enter when you're ready.

            If you already have a draft or a reply is in progress, the guide keeps your work and asks you to finish or clear it first.
            """),

        // ── Chat ────────────────────────────────────────────────────────────

        ["Starting a New Conversation"] = new("Starting a New Conversation",
            """
            Click New conversation at the top of the journal, type /new, or press Ctrl+N.

            The conversation you were in is saved first, and stays in your journal under the title of its first message.

            Each conversation is separate. TalkBuddy doesn't remember one conversation in another, except for notes you choose to keep in "What I remember."
            """),

        ["Your Journal"] = new("Your Journal",
            """
            The journal on the left holds every conversation, newest first. Everything is saved automatically.

            • Click a conversation to reopen it, exactly where you left it. You can keep talking.
            • "Search your journal" finds conversations by words in their title.
            • Right-click a conversation to Rename or Delete it.
            • Hide the journal to give the chat more room. A slim strip of dots stays for your recent conversations; open the journal again from that strip, or type /journal.

            When you reopen an older conversation, the line under the soul's name says "from an earlier chat."
            """),

        ["Commands and Shortcuts"] = new("Commands and Shortcuts",
            """
            Type / in the chat box (or press Ctrl+K) for the command menu:

            /picture    Paint a picture right here in the chat
            /lightbox   Open the Lightbox to make or change pictures
            /soul       Switch personality
            /model      Choose a model
            /memory     What I remember
            /journal    Show past conversations
            /new        Start a new conversation
            /export     Save this chat as a file

            Keyboard shortcuts:
            Enter           Send your message
            Shift+Enter     A new line without sending
            Esc             Stop a reply, stop listening, or stop reading aloud
            Ctrl+N          New conversation
            Ctrl+K          The command menu
            Ctrl+,          Settings
            Ctrl+E          Save this chat as a file
            Ctrl+I          Open the Lightbox
            """),

        ["Copying and Saving Chats"] = new("Copying and Saving Chats",
            """
            Conversations save themselves after every reply, when you switch conversations or models, and when you close TalkBuddy.

            Copy one message: click "copy" under it, or right-click it and choose "Copy message."

            Copy the whole conversation: open the More menu (the three dots at the top) and choose "Copy the whole chat."

            Save a conversation as a file: More menu, "Save this chat as a file" (or /export, or Ctrl+E). Choose Markdown (.md) or plain text (.txt) and where to save it. The file lists who said what, plus the names of any attached documents.
            """),

        ["Retrying and Editing Messages"] = new("Retrying and Editing Messages",
            """
            Under your most recent question you'll find "edit" and "try again." The latest reply has "try again" too.

            • "try again" asks the same question again and replaces its latest reply, without adding a duplicate question. Anything you've already typed for your next message is kept.
            • "edit" opens your latest question for changes. "Send edit" replaces that question and its reply; Cancel leaves them as they were.

            If the model finishes without an answer, or something goes wrong, TalkBuddy keeps your question and says what happened, with a way to try again. These notes are saved with the conversation, so an older unanswered question can be retried after reopening it.

            While a reply is on its way you'll see how long it has been waiting, and Stop. "try again" becomes available once the model has fully stopped.
            """),

        ["Thinking Models"] = new("Thinking Models",
            """
            Some models think before they answer. While they think, a small "Thinking" pill appears above the reply and fills in as they go. Click it to read their thoughts; the answer follows underneath.

            Thinking makes answers better for tricky questions, but takes longer: a long think can take a minute before the first word of the answer.

            If a model runs out of room in the middle of a thought, TalkBuddy shows the thinking so far and says so plainly, instead of an empty reply. See "Memory for a Conversation" and "I Ran Out of Room."
            """),

        ["Memory for a Conversation"] = new("Memory for a Conversation",
            """
            A model can only keep so much of a conversation in mind at once. This is measured in tokens (a token is roughly three quarters of a word).

            Settings, Chat, "Memory for a conversation":
            • Automatic (on by default): each time a model loads, TalkBuddy works out how much fits on your graphics card with the whole model still on it, and uses between 8,192 and 16,384 tokens. Enough for thinking models to finish, without holding the whole card when you're doing something else.
            • Turn Automatic off to choose a size yourself with the slider. Bigger remembers longer chats but uses more graphics memory, and can push part of the model off the card, which is slower.

            When a conversation grows past its memory, the oldest parts fall out of mind. Starting a new conversation gives a fresh start.
            """),

        ["What I Remember"] = new("What I Remember",
            """
            "What I remember" is a small collection of notes TalkBuddy can keep across conversations and souls. The notes stay on your computer.

            Open it with its icon at the top of the chat (the tooltip says "What I remember"), or type /memory.

            To add a note:
            • Click "New note," write a short fact or preference, then "Save note."
            • Or click "remember this" under a reply (or right-click a message and choose "Remember this"). If you selected some text first, that becomes the draft; otherwise the whole message does. Edit it before saving.

            To change or remove a note, select it, then "Save note" or "Delete note."

            All notes share 8,000 characters. The counter shows how much room is left for the note you're writing. Notes the model writes itself are kept short.

            How TalkBuddy uses them: with Tools on and a workspace chosen, you can ask it to remember something or to read your notes. Notes are not added to every reply automatically. Viewing and editing notes yourself needs no model and no Tools.
            """),

        ["Attaching Documents"] = new("Attaching Documents",
            """
            Click "Attach" above the chat box, or drop documents onto the chat. TalkBuddy reads PDF, Word (.docx) and plain text files such as .txt, .md, .csv, .json, .log, .xml or .yaml. Older .doc files need saving as .docx first.

            Then ask about them: "When is the meeting?" or "Summarize the key points." Tools and a workspace are not needed.

            Limits, shown in the document list:
            • Up to 3 documents per conversation, each 20 MB or smaller.
            • Up to 8,000 characters of their text in total, in the order you add them. Long documents show how much was included.
            • Scanned PDFs that are only pictures need text recognition (OCR) first.

            Everything is read on this computer. The included text is saved with the conversation, so reopening it works even if the original file has moved. "Remove" stops including a document in future replies; it doesn't erase what was already said. A new conversation starts with no documents.
            """),

        // ── Voice ───────────────────────────────────────────────────────────

        ["Talking with Your Voice"] = new("Talking with Your Voice",
            """
            You can talk to TalkBuddy instead of typing. Everything happens on this computer; your voice never goes anywhere.

            1. Click the microphone beside the message box. A ring around it grows and shrinks with your voice.
            2. Say what you'd like.
            3. Click the microphone again. TalkBuddy writes down what you said, usually within a second or two.

            Your words appear in the message box so you can fix anything before pressing Enter. If you'd rather they were sent straight away, choose "Send them" in Settings, Voice, "After I speak."

            Esc stops listening without keeping anything. TalkBuddy listens for up to two minutes at a time.

            Tips:
            • Speak at a normal pace, a little closer to the microphone than usual.
            • In a noisy room, or if it mishears your accent, choose "Accurate" under Settings, Voice, "Listening model" (the online helper's Voice card can add it).
            • Talking needs the voice files first: the online helper's Voice card downloads them once (about 225 MB).
            """),

        ["Hearing Replies"] = new("Hearing Replies",
            """
            TalkBuddy can read its replies aloud in a natural voice, made on this computer.

            • Click "listen" under any reply to hear it. It turns into "stop" while it reads.
            • To hear every reply as it arrives, turn on "Read replies aloud" in Settings, Voice. TalkBuddy starts speaking after the first sentence, while the rest is still being written.

            Code is never read out (TalkBuddy says there's some code on screen instead), links are called "a link," and emoji are skipped.

            Stop, Esc, a new conversation, or clicking the microphone all stop the reading.

            Voices: each soul can have its own voice (choose it in the Souls window, with a Listen button to hear it say hello). Souls without one use the voice in Settings, Voice, where you can also set the speaking speed. There are over twenty English voices, American and British.
            """),

        // ── Souls ───────────────────────────────────────────────────────────

        ["What Are Souls?"] = new("What Are Souls?",
            """
            Souls are personalities for TalkBuddy. Each one tells the model who to be: its name, how it talks, what it focuses on and what to be careful about.

            TalkBuddy comes with eight:
            • TalkBuddy Default: friendly, curious, honest. The baseline.
            • Gentle Guide: patient, clear and warm, made for first-time AI users.
            • Creative Writer: leans into narrative, imagery and voice.
            • Code Buddy: terse and practical, working code first.
            • Dungeon GM: stays in character, with improv energy.
            • Miss Fae: warm and direct, prose over bullet points.
            • Clyde: direct, curious and honest about what it doesn't know.
            • Blank Slate: no personality at all, just the model.

            Each soul has its own glow colour, which tints the orb and the light behind the window.
            """),

        ["Switching Souls"] = new("Switching Souls",
            """
            Click the soul's name at the top, then "Switch personality" (or type /soul). Your favorites are listed first, then everyone else; "talking now" marks the current soul.

            One click switches. Your conversation stays; the new personality takes over from the next reply.

            Click the star beside a soul to make it a favorite. "Make or change souls" at the bottom opens the Souls window.
            """),

        ["The Souls Window"] = new("The Souls Window",
            """
            The Souls window is where you look after your souls. Open it from the More menu ("Souls"), or with "Make or change souls" in the soul picker.

            The library is on the left. Click a soul to open it on the right, where you can:
            • Change its name, its one-line description and its glow colour.
            • Shape its personality with traits (see "Forging a New Soul").
            • Edit exactly what TalkBuddy is told, under "What TalkBuddy is told (you can edit this)."
            • Click "Say hello" to hear a short greeting from the loaded model.
            • "Save soul," or "Undo changes."
            • "Talk with" switches to it and closes the window.

            "Import a soul file" adds a .md soul file someone shared with you.

            The souls that come with TalkBuddy are protected: saving changes to one makes your own copy, named "(custom)," so the original stays safe. Deleting a soul you made moves its file to the Recycle Bin.
            """),

        ["Forging a New Soul"] = new("Forging a New Soul",
            """
            The first card in the Souls window, "Forge a new soul," starts a brand-new personality from rolled traits. "Soul Forge" in the More menu goes straight there.

            The traits: archetype, tone, favorite subject, two quirks, way of speaking, how much they say, a backstory and a name style.

            • Click the dice beside a trait to roll just that one.
            • Click the pin beside a trait to keep it while you roll the rest.
            • "Roll everything" rolls every trait that isn't pinned.

            As you roll, the words TalkBuddy is told are rewritten to match. Once you type over those words yourself, rolling leaves them alone; "Rewrite from personality" brings the traits back in.

            Try it with "Say hello," then "Save soul." Souls written by hand show "Shape with the forge" if you'd like the forge to give them traits.
            """),

        ["Binding a Soul to a Model"] = new("Binding a Soul to a Model",
            """
            Some souls shine with a particular model. You can pair them so choosing the soul always brings its model.

            1. Choose the soul and the model you want together.
            2. Click the names at the top, then "Always use this model with this personality."

            From then on, choosing that soul loads its model. To undo the pairing, choose the same option again.
            """),

        // ── Pictures ────────────────────────────────────────────────────────

        ["The Lightbox"] = new("The Lightbox",
            """
            The Lightbox is where TalkBuddy makes and changes pictures. Open it with the picture icon at the top, /lightbox, or Ctrl+I. It works entirely on this computer.

            Its tabs:
            • Create: a brand-new picture from a description.
            • Restyle: change the look of a whole photo (time of day, weather, style).
            • Erase: paint over part of a photo to remove or change it; the rest stays exactly as it was.
            • Instruct: type a change as an instruction, like "make it night." Needs an edit model.

            Along the bottom, the album shows your recent pictures. Under a finished picture you'll find "Edit this picture" and "Bring to life."

            Pictures need their own model, separate from chat models. See "Choosing a Picture Model." A graphics card makes a very big difference: a picture takes seconds on a good card and minutes without one.
            """),

        ["Choosing a Picture Model"] = new("Choosing a Picture Model",
            """
            Click the "Painting with" chip at the top of the Lightbox to choose a picture model, see what it needs, or add one ("Add model" copies a model file into your picture models folder).

            Picture models are large files (2 to 20 GB), usually .safetensors or .gguf. Popular families:
            • Stable Diffusion 1.5: older, light, runs almost anywhere.
            • SDXL (and Pony, Illustrious): sharper, 1024 pixels, needs more memory.
            • Z-Image Turbo, FLUX and FLUX.2 klein: newer, very good, fast with few steps.
            • Qwen-Image-Edit, FLUX Kontext, FLUX.2: also follow instructions in the Instruct tab.

            Some newer models need helper files: a text encoder (CLIP, T5 or an LLM such as Qwen3) and a VAE. Under "What it needs," TalkBuddy picks matching files from your folders automatically. If one is missing, it says which.

            "Best settings for this model" sets size, steps and the rest to suit the model's family. This also happens by itself when you pick a different model.

            Folders: Settings, Pictures, "Picture models," and "Extras (optional)" for styles, VAEs and encoders.
            """),

        ["Your First Picture"] = new("Your First Picture",
            """
            1. Open the Lightbox and make sure a model is chosen under "Painting with."
            2. On the Create tab, describe the picture: "a cozy log cabin in the snow, warm light in the windows, pine trees."
            3. Optional: under "Things to avoid," list what you don't want. The quick chips "No text" and "Hands" add common ones.
            4. Click Develop. You'll see each stage, and a preview that sharpens as it goes.
            5. The finished picture is saved to your album automatically. The floppy disk on the print saves a copy somewhere else.

            Tips:
            • Describe lighting, mood and style, not just the subject.
            • Click Develop again for a different picture each time.
            • "enhance" lets the chat model expand a short description first.
            • "history" and "library" bring back earlier prompts; "keep prompt" saves this one to your library.
            """),

        ["Picture Size and Shape"] = new("Picture Size and Shape",
            """
            Choose a shape (Square, Portrait, Landscape or Wide) and a size (512, 768 or 1024). Each model has sizes it was trained for: SD 1.5 suits 512 to 768, while SDXL, FLUX and Z-Image suit 1024. "Best settings for this model" picks for you.

            Quick settings:
            • Speed: 512 pixels, 15 steps, the fastest look.
            • Small: 512 pixels, uses the least graphics memory.
            • Quality: 768 pixels, 30 steps, more detail.

            Bigger pictures take longer: 1024 pixels takes about four times as long as 512. Try ideas small, then make the keeper big.

            Advanced (the sheet over the picture) holds width and height, steps, how closely to follow the prompt (CFG), the sampler, the seed, and "Extra detail pass (Hires Fix)," which makes the picture, enlarges it and refines it: sharper, about twice as slow.
            """),

        ["Changing a Photo"] = new("Changing a Photo",
            """
            Choose a tab, then "Choose photo" or drag a photo onto the picture. You can also click "Edit this picture" under anything you've made.

            Restyle changes the whole photo. "How much to change" sets how far it may stray: low keeps the photo, high reimagines it. Describe the result you want.

            Erase changes only what you paint. Paint with the brush (right-click erases your paint), then:
            • With "Remove what I paint" on, the painted part is removed and filled from its surroundings.
            • With it off, the painted part is changed but kept, like recolouring an outfit.
            Everything you didn't paint comes back untouched, at full size.

            Instruct follows a written instruction such as "make it night" or "give him a red scarf." It needs an edit model (Qwen-Image-Edit, FLUX Kontext or FLUX.2).

            "Show before" flips between the original and the result. "Edit this result" uses the result as the new starting photo for another change.
            """),

        ["Pictures in Chat"] = new("Pictures in Chat",
            """
            Type /picture followed by a description, right in the chat:

            /picture a red fox reading a book by a campfire

            (/pic, /paint and /draw work too.) TalkBuddy paints it with the picture model you used last in the Lightbox, shows a preview as it develops, and puts the finished picture in the conversation. It's saved with the chat and in your album. Click the picture to open it.

            No chat model is needed for this, only a picture model. If you haven't chosen one yet, open the Lightbox once and pick one.

            The description can be improved before painting. See "Prompt Enhancement."
            """),

        ["Prompt Enhancement"] = new("Prompt Enhancement",
            """
            Short descriptions often make plain pictures. TalkBuddy can expand yours with detail about light, setting and style before painting.

            For /picture in chat and for the Video Studio (Settings, Pictures, "Prompt enhancement for /picture and videos"):
            • Off: your words are used exactly as typed.
            • By the soul: the soul you're talking with rewrites the description in its own way. Results vary with its personality, which can be half the fun.
            • Professional: a neutral writer expands it the same way whoever you're talking with.

            The expanded description is shown under the picture. If the chat model isn't loaded or takes too long, TalkBuddy simply uses your own words.

            The length suits the picture model: about 50 words for older Stable Diffusion 1.5 and SDXL models (they read only about that many, so the most important things go first), up to 80 for newer ones like FLUX, Z-Image and Qwen-Image.

            Video models gain the most from it: they follow a detailed description, told in order, far better than a short idea. In the Video Studio each take shows the description it was filmed from, and "Reuse words" puts it back in the box so you can change it. Descriptions of 60 words or more are filmed as written. If the chat model is resting to make room for a video, it wakes for a moment to write the description (the same words again reuse the last description).

            In the Lightbox, the "enhance" button does the same for the prompt box, using the loaded chat model. Check the result, edit if you like, then Develop.
            """),

        ["Bring to Life"] = new("Bring to Life",
            """
            "Bring to life" turns a picture into a short moving clip. Click it under any finished picture in the Lightbox.

            Describe what should happen ("the fox wakes up, stretches and looks around while snow falls"), choose a length (2, 3 or 5 seconds), and start. The chat model rests while the clip is made, then comes back.

            It takes a while: about a minute and a half for 2 seconds on a 12 GB graphics card, longer for 5 seconds. The clip plays on a loop when it's done and is saved as an animated picture in your album folder; "Show file" opens it there.

            What it needs:
            • The built-in picture engine (the online helper installs it: "Picture engine").
            • A video model, such as Wan 2.2 TI2V 5B (about 5 GB), in your video folder. By default that's a "Video" folder next to your picture models folder.
            """),

        ["Video Studio"] = new("Video Studio",
            """
            The Video Studio makes short clips, all on this computer. Open it from the More menu, by typing /video in the chat, or with "Video" in the Lightbox ("Video Studio" under a finished picture starts from that picture).

            Four kinds of clip, as tabs at the top:
            • Describe: a clip from words alone ("a paper lantern drifts up over a lake at dusk").
            • From a picture: brings a picture to life. Click a picture in the album on the left, or open one with +.
            • First and last: give the first and the last picture, and the model fills in the motion between. This needs a model made for it, such as Wan 2.1 FLF2V 14B; Wan 2.2 5B can't do it.
            • Keep going: films what happens next and joins it on to a take, starting from its last frame so the join doesn't jump.

            Shape and size: in Describe, pick a shape (Wide, Tall, Square, Classic or Cinema), then click it again for its sizes. Small is quickest, Standard is a good balance, HD (720p) is sharpest. With a picture, the shape follows the picture and you only pick the size. Length is 2, 3 or 5 seconds; Quality is Quick, Balanced or Best.

            Each time you press Film it, a new take appears on the right, so you can compare tries. Under the chosen take: Keep going, Last frame (start a new clip from its last frame), show the file, or delete it (it goes to the Recycle Bin). Every take is saved in your album folder as an animated picture, with its description beside it.

            The player: play and pause, a frame back or forward, drag along the bar, loop, and 0.5×, 1× or 2× speed. Marks on the bar show where Keep going joined clips.

            Styles: video LoRAs from your styles folder. TalkBuddy reads each file and only offers the ones made for the model in use; the others are shown greyed with the model they belong to. Speed-up styles (such as lightx2v) film in a few steps instead of twenty.

            More: a seed (the same seed and words give the same clip) and things to avoid.

            How long it takes: the estimate under Film it was measured on a 12 GB card. A 3-second clip at Standard size takes about 2 minutes; HD and 5-second clips take much longer, and the size menu shows each one's time. While a clip is made, the chat model rests and the Lightbox waits; both come back afterwards. The studio is an ordinary window, so everything else stays usable.

            What it needs: the built-in picture engine (the online helper installs it) and a Wan video model, such as Wan 2.2 TI2V 5B (about 5 GB), in your video folder, with its VAE and the UMT5 text encoder. If something is missing, the studio says what, right above the shapes.
            """),

        ["Your Album and Seeds"] = new("Your Album and Seeds",
            """
            Every picture you make is saved automatically to your album folder (Settings, Pictures, "Album"; leave it empty for TalkBuddy's own folder). The strip along the bottom of the Lightbox shows the newest; the folder icon opens the whole album.

            Click a picture in the album to bring it back along with its description and things to avoid. TalkBuddy also shows how it was made: the seed, size and steps.

            Seeds: every picture starts from a number called a seed. The same model, description, settings and seed give the same picture again. To make variations of a picture you like, put its seed in Advanced, "Seed," and change the description a little. Set it back to -1 for a new picture each time.
            """),

        ["Styles and VAEs"] = new("Styles and VAEs",
            """
            Styles (LoRAs) are small add-on files that teach a picture model a look or subject: watercolour, pixel art, a particular character, better hands. Put them in your styles folder (Settings, Pictures, "Extras (optional)"), click "styles" in the Lightbox, choose some and set their strength: around 0.5 is subtle, 1.0 is full. Too many at once, or too strong, can look strange. A style must match the model's family (an SDXL style for an SDXL model).

            A VAE "develops" the finished picture, setting its colour and fine detail. Most models have one built in. Some need a separate one (FLUX, Z-Image, Qwen-Image), and TalkBuddy picks a matching one from your VAE folder automatically. If pictures look washed out or muddy, an older SD 1.5 model may want an outside VAE.
            """),

        ["Pictures and Chat Together"] = new("Pictures and Chat Together",
            """
            Chat models and picture models both want room on your graphics card. When there isn't room for both, TalkBuddy pauses the chat model while painting and brings it back afterwards. The first reply after that can take a moment longer.

            Settings, Pictures, "Pause the chat model while painting":
            • Automatically: pause only when the two won't fit together, or when Low VRAM is on.
            • Always: always make room first. Safest on smaller cards.
            • Never: keep the chat model loaded. Pictures may be slower.

            Two picture engines: the built-in picture engine (installed by the online helper) runs beside TalkBuddy and is the default once installed; if it ever runs out of memory, TalkBuddy keeps running. "Use the classic picture engine" runs pictures inside TalkBuddy instead, with no extra install. The classic engine's very first picture on a new graphics card takes a minute or so while the card's driver gets ready.
            """),

        // ── Settings ────────────────────────────────────────────────────────

        ["Themes and Text Size"] = new("Themes and Text Size",
            """
            Settings, "Look and feel":

            Theme: Hearth (the warm default), Dark, Banana, Boujee, Cyberpunk, Opulent, High contrast and Obsidian. The theme changes as you pick it, so you can preview it.

            Text size: Small, Medium or Large, for the conversation.

            Gentle animations: the orb breathes and pulses while it thinks. Turn this off for a completely still screen.

            For easier reading, try High contrast with Large text. The Gentle Guide soul answers in plain, simple language.
            """),

        ["Simple View"] = new("Simple View",
            """
            Simple view hides the journal and the model choice, leaving just the conversation. It's handy when sharing TalkBuddy with someone who doesn't need the extra controls.

            Turn it on or off from the More menu ("Simple view" or "Full view"). TalkBuddy remembers which you used last. The soul, the chat and "What I remember" all keep working.
            """),

        ["Chat Engines"] = new("Chat Engines",
            """
            Settings, Chat, "Chat engine" chooses what runs your chat model. Everything stays on this computer.

            • Built-in engine: runs llama.cpp beside TalkBuddy. Newer models, quicker replies in long chats, and Tools work. The online helper installs and updates it. Recommended.
            • Classic engine: runs inside TalkBuddy itself, with nothing extra to install, for computers that never go online. It uses an NVIDIA graphics card when NVIDIA's runtime files are present: the helper's "Graphics card for the classic engines" installs them, and the built-in engines bring their own.
            • Ollama: talk through Ollama if you already use it.
            • Your own llama.cpp server: for a server you start yourself.

            If a model won't run on one engine, another may manage it. The built-in engine usually supports new model families first.
            """),

        ["Graphics Card Settings"] = new("Graphics Card Settings",
            """
            Settings, Chat, "Choose the graphics settings for me" is on by default: TalkBuddy reads each model's size, checks your graphics card (or cards) and decides how much of the model goes on the card and how much stays in main memory.

            Turn it off to choose yourself: all on the graphics card, all on the processor, or a set number of layers on the card. Changes apply the next time a model loads.

            The model picker's Fits, Tight, Shared and Too big labels use the same reckoning. These are estimates: other programs on the card, games especially, change what actually fits.
            """),

        ["Staying Offline"] = new("Staying Offline",
            """
            TalkBuddy has no internet code at all. Chat, pictures, souls and everything else work with no connection.

            The online helper is a separate program for the things that do need the internet: downloading models, installing the engines, and setting up Ollama.

            To keep TalkBuddy completely offline: Settings, "Privacy and help," turn on "Stay completely offline." The Online helper disappears from the More menu, and the empty-screen card only offers "I already have a model file." Turn it off again any time.
            """),

        // ── Tools ───────────────────────────────────────────────────────────

        ["What Are Agent Tools?"] = new("What Are Agent Tools?",
            """
            Tools let TalkBuddy work with files in one folder you choose, your workspace. Instead of only answering, it can read, write and organize files there.

            Things to ask:
            • "What files are in my workspace?"
            • "Make a shopping list called groceries.txt."
            • "Read my notes.txt and summarize it."
            • "Number the steps in recipe.txt."

            While it works, small notes in the chat show each step, like "Reading notes.txt."

            Everything stays inside the workspace folder; TalkBuddy can't touch anything outside it. It asks before changing files if you want it to, and always asks before deleting (deleted files go to the Recycle Bin).

            Smaller models get fewer, simpler tools so they don't get confused. Tools work best with the built-in engine, Ollama or your own llama.cpp server, which use the model's own tool support.
            """),

        ["Setting Up Agent Tools"] = new("Setting Up Agent Tools",
            """
            1. Settings, Tools: turn on "Allow tools."
            2. "Workspace folder": choose a folder, such as a new "TalkBuddy Workspace" folder in Documents. This is the only folder Tools can see.
            3. "Ask me before changing files": recommended. You'll approve each change.
            4. Save.

            The Tools pill at the top of the chat turns them on and off any time and glows while they're on.

            "How many tools" is Automatic by default, sized to the model. "Every tool for every model (advanced)" removes that limit.

            Try asking "What files are in my workspace?"
            """),

        // ── Online helper ───────────────────────────────────────────────────

        ["The Online Helper"] = new("The Online Helper",
            """
            The online helper is the only part of TalkBuddy that uses the internet. Open it from the More menu ("Online helper"). Close it and TalkBuddy keeps working offline.

            What it does:
            • Get started: the engine and a first model to talk with, two buttons from start to finish.
            • Find and download models: browse Hugging Face and Civitai, or paste a download link.
            • Engine and llama.cpp server: install or update the built-in chat engine.
            • Picture engine: install or update the built-in picture engine.
            • Graphics card for the classic engines: NVIDIA's runtime files, so the classic engines can use your card.
            • Ollama: install it and pull a model, if you prefer Ollama.
            • Voice: the speaking and listening files, so you can talk with TalkBuddy.
            • Updates: tells you when a newer TalkBuddy is out and opens its download page. It never installs anything by itself.

            Downloads land in your TalkBuddy folders, and TalkBuddy picks them up by itself.
            """),

        ["Downloading Models"] = new("Downloading Models",
            """
            In the online helper:

            The starter list ("Get started") suggests a few chat models with a note on how each fits your computer. One click downloads.

            "Browse" opens a browser limited to model sites (Hugging Face and Civitai). Click a model file's download link and the helper's downloader takes over, showing progress, speed and time left.

            "Link" downloads from a link you paste.

            The helper puts each file where it belongs: chat models in your models folder, picture models, styles, VAEs, encoders and video models in theirs.

            What to look for:
            • Chat models: .gguf files, ideally Q4_K_M or Q5_K_M.
            • Big models often come in parts (name-00001-of-00003.gguf, or name.gguf.part1of2). Download any one part and the helper fetches all of them into one folder, skipping parts you already have. Parts named ".part1of2" are joined into one file afterwards.
            • Picture models: .safetensors or .gguf. On Civitai, look for "Checkpoint."
            """),

        ["Ollama and Your Own Server"] = new("Ollama and Your Own Server",
            """
            You don't need either: the built-in engine covers everything. They're here if you already use them.

            Ollama: in the online helper, the Ollama card checks whether it's installed, starts it, and can pull a starter model. Then in TalkBuddy: Settings, Chat, "Chat engine," choose Ollama.

            Your own llama.cpp server: start llama-server yourself (the helper's "Engine and llama.cpp server" window can install and run one), then choose "Your own llama.cpp server" in Settings. TalkBuddy talks to it at the address you give.

            For graphics card speed, llama-server needs NVIDIA's runtime files (cudart, cublas, cublasLt) in its own folder. The helper's installer includes them.
            """),

        // ── Troubleshooting ─────────────────────────────────────────────────

        ["Model Won't Load"] = new("Model Won't Load",
            """
            TalkBuddy explains what went wrong in plain words. The usual causes:

            Too big for this computer
            The model picker says "Too big," or loading runs out of memory. Choose a smaller model or a smaller packing (Q4 instead of Q8).

            Not a chat model
            Chat models are .gguf files. A .safetensors file is usually a picture model; open it in the Lightbox instead.

            A part is missing
            A model in several parts needs all of them in one folder. TalkBuddy says which part is missing.

            A broken or unfinished download
            Delete the file and download it again.

            The file moved
            Click "Look for new models" in the model picker, and check your folders in Settings, Chat.

            A new model family
            Very new models may need a newer engine. The online helper updates the built-in engine; the classic engine catches up more slowly.

            If TalkBuddy closed while loading, it skips loading that model automatically next time and tells you which one it was.
            """),

        ["Slow Replies"] = new("Slow Replies",
            """
            • Check the model picker. "Shared" models run partly from main memory and are slower; a "Fits" model is fastest.
            • Use the built-in engine (Settings, Chat). It's much quicker in long chats.
            • Games and other programs on the graphics card leave less room for the model. Closing them helps.
            • Thinking models take time to think before the first word appears. The Thinking pill shows they're working.
            • A smaller model or packing (Q4_K_M) is faster.

            Pictures slow? Use a smaller size or fewer steps while trying ideas, or a fast model such as Z-Image Turbo or FLUX.2 klein.

            Looks stuck? Click Stop or press Esc. Loading a big model the first time can take a minute. If nothing changes, close and reopen TalkBuddy; your conversations are saved.
            """),

        ["I Ran Out of Room"] = new("I Ran Out of Room",
            """
            "I was still thinking when I ran out of room" means the model used up its conversation memory before it finished thinking.

            What helps:
            • Click "try again." Thinking models think for different lengths each time.
            • Make sure Settings, Chat, "Memory for a conversation" is on Automatic, or raise the slider.
            • Start a new conversation. A long conversation uses up memory too.
            • Ask a simpler, more specific question.
            """),

        ["Picture or Video Failed"] = new("Picture or Video Failed",
            """
            Read the message in the Lightbox first; it usually names what's missing.

            Missing helper files
            Newer models need a matching text encoder and VAE. Under "What it needs," TalkBuddy shows what it picked and what it couldn't find. Download the missing file into the right folder (the online helper can).

            Out of graphics memory
            Turn on "Low VRAM" under "Painting with," choose a smaller size, or set "Pause the chat model while painting" to Always.

            A plain grey, black or noisy picture
            Usually the wrong VAE or encoder for the model. Click "Best settings for this model" and check "What it needs."

            Instruct does nothing useful
            Instruct needs an edit model such as Qwen-Image-Edit, FLUX Kontext or FLUX.2.

            Bring to life won't start
            It needs the built-in picture engine and a Wan video model in your video folder. See "Bring to Life."
            """),

        ["My Journal is Empty"] = new("My Journal is Empty",
            """
            • Is the journal hidden? Open it from the slim strip on the left or with /journal. Simple view hides it too (More menu, "Full view").
            • Is there text in "Search your journal"? Clear it.
            • Conversations are stored in %AppData%\TalkBuddy\Conversations, one file each. Type that into File Explorer's address bar to look. If the files are there, closing and reopening TalkBuddy usually brings them back.
            • A completely empty conversation isn't kept, so it won't appear.
            """),

        ["Health Check and Logs"] = new("Health Check and Logs",
            """
            Health check: Settings, "Privacy and help," "Health check" looks for common problems (models not found, engines missing, Tools not set up) and says what to fix.

            Logs: TalkBuddy writes notes about what happened to %AppData%\TalkBuddy (type that into File Explorer's address bar):
            • engine.log: the built-in chat engine, including which settings it chose and why.
            • picture-engine.log: the built-in picture engine.
            • imagegen.log: the classic picture engine.

            They open in Notepad. If you're asking someone for help, the right log shows them exactly what went wrong.

            Restarting TalkBuddy fixes a surprising number of things, and your settings and conversations are always saved.
            """),
    };

    public HowToWindow() : this(null) { }

    public HowToWindow(Func<string, bool>? useStarter)
    {
        _useStarter = useStarter;
        InitializeComponent();
    }

    /// <summary>Every topic name, for checks that the topic list and the texts match.</summary>
    internal static IReadOnlyCollection<string> TopicNames => _content.Keys;

    private GuidedChatWindow? _guide;

    // The optional guide is an ordinary window beside Help and the chat (one at a time)
    private void GuidedChatBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (Helpers.ToolWindows.Bring(_guide)) return;
        var guide = new GuidedChatWindow(_useStarter);
        _guide = guide;
        guide.Closed += (_, _) => { if (ReferenceEquals(_guide, guide)) _guide = null; };
        Helpers.ToolWindows.Show(guide, this);
    }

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
