using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TalkBuddy.Views;

/// <summary>
/// The How-To guide. Topic names in HowToWindow.axaml must match the keys below exactly.
/// Rewritten 2026-11-25 for the Hearth screens, and checked against the app again 2026-11-27 (the Video
/// Studio and its models, helper files and Get buttons, prompt enhancement and description lengths, typed
/// commands). Keep labels in quotes identical to the app's own.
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
            TalkBuddy is a companion that lives entirely on your own computer. You can talk with it, ask it questions, get help writing, and make pictures and short videos, all without an account and without anything leaving your computer.

            TalkBuddy itself has no internet connection at all. The lock at the top of the window says so (point at it to read more). Only the separate online helper can download things, and only when you open it.

            What you can do:
            • Chat by typing, or talk out loud and hear the replies read back.
            • Give TalkBuddy a personality, called a soul, or forge one of your own.
            • Make and change pictures in the Lightbox, or right in the chat with /picture.
            • Make short video clips in the Video Studio ("Video" on the left, or type /video), or turn a picture into a moving one with "Bring to life" under any picture in the Lightbox (it opens the Video Studio with that picture).
            • Attach documents and ask about them.
            • Keep notes TalkBuddy can use across conversations in "What I remember."
            • Let TalkBuddy work with files in one folder you choose, with Tools.
            • Everything is saved automatically in your journal.

            The big places are always on the left, under your conversations: Pictures (the Lightbox), Video (the Video Studio), Souls, and Settings at the bottom. In Simple view, which hides the left side, Pictures and Settings sit at the top instead, and the More menu (the three dots at the top) has everything.

            To start, you need one model file: the "brain" TalkBuddy thinks with. If you don't have one yet, the empty chat screen offers to get one for you. See "Getting a Model."
            """),

        ["Your First Chat"] = new("Your First Chat",
            """
            1. Make sure a model is chosen
            The top of the window shows who you're talking with, with the model underneath. If it says "Choose a model to start talking," click there, then click "Choose a model" in the card that opens (or type /model) and pick one.

            2. Type your message
            Click the box at the bottom ("Say something, or type / for commands") and write what you'd like. On an empty chat you can also click one of the starters, like "Tell me what you can do."

            3. Send it
            Press Enter, or click the send arrow. For a new line without sending, press Shift+Enter.

            4. Keep going
            TalkBuddy remembers the conversation so far, so you can refer back to earlier messages. Very long chats eventually lose their oldest parts; see "Memory for a Conversation."

            Tips:
            • Be specific. "What are the easiest indoor plants to keep alive?" works better than "Tell me about plants."
            • To interrupt a long reply, click Stop or press Esc.
            • Not happy with an answer? Click "try again" under it for a fresh one.
            • Rather talk than type? Click the microphone beside the box. See "Talking with Your Voice."
            • A "think" button beside the box means your model thinks before answering. Click it off for quicker everyday replies; see "Thinking Models."
            • Some models can see pictures: attach one, drop it on the chat, or paste a screenshot. See "Showing Pictures to Your Model."
            """),

        ["Getting a Model"] = new("Getting a Model",
            """
            A model is one file (it ends in .gguf) that TalkBuddy thinks with. When TalkBuddy can't find one, the empty chat screen shows "Before we can talk, I need a model" with these choices:

            • "Get a model for me" opens TalkBuddy's online helper at its starter page. Step 1 installs the engine if it isn't there yet; step 2, "Someone to talk with," lists a handful of good models, each marked by how well it fits your computer. A model's Download button opens the downloader with everything filled in; press Download there to start. TalkBuddy itself never goes online. (This choice shows only when the online helper is installed and "Stay completely offline" is off.)
            • "I already have a model file" lets you pick a .gguf file you already have. It stays where it is; TalkBuddy remembers its folder.
            • "Not now" closes the card. It comes back the next time TalkBuddy starts, if there's still no model.

            When a download finishes, TalkBuddy notices the new file by itself: a note says "New model found," and the card "Your model is here" offers "Start talking."

            Where models live: Settings, Chat, "Main models folder," plus any folders under "Also look in." Models that come in several parts (name-00001-of-00003.gguf) are listed once; keep all the parts together in one folder.
            """),

        ["Choosing a Chat Model"] = new("Choosing a Chat Model",
            """
            Click the name at the top of the window, then the model in the card that opens ("Choose a model" if none is chosen yet), or type /model. In the model picker, search by name, click "Favorite" on the ones you use most so they stay at the top, and click "Use this model" (or double-click a model).

            Each model shows its size (like 12B), its packing (like Q4_K_M), how many GB it is, and how it fits your computer:
            • Fits: the whole model sits on your graphics card. Fastest.
            • Shared: bigger than your graphics card, so part of it runs from your computer's main memory. It works, just slower.
            • Processor: no supported graphics card was found, so it runs on the processor. It works, just slower.
            • Too big: it won't fit in your graphics card and memory together, and probably won't load.
            • Experts: a "mixture of experts" model. Only a small part of it works on each word, so it stays fairly quick even when it's Shared.
            • Quick on processor: on a computer without an NVIDIA card, these packings (Q4_0 and IQ4_NL) run fastest.

            The fit labels are for the built-in and classic engines; Ollama and your own server decide for themselves.

            Choosing a different model keeps your conversation. Use New conversation for a fresh start. Added a model while TalkBuddy was open? The refresh button beside the model ("Look for new models") finds it.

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
            • Without a graphics card, Q4_0 or IQ4_NL files often run fastest on the processor (the model picker marks them "Quick on processor"). Turning on your memory's speed profile (often called XMP or EXPO in the computer's setup screen) helps too.

            How much goes on the graphics card is chosen for you; see "Graphics Card Settings."
            """),

        ["What is a Soul?"] = new("What is a Soul?",
            """
            A soul is the personality TalkBuddy talks with: how it speaks, what it cares about, even its name and its voice. It's given to the model at the start of every conversation.

            A few that come with TalkBuddy:
            • TalkBuddy: friendly, curious and honest. The default.
            • Gentle Guide: patient and plain-spoken, made for anyone new to AI.
            • Creative Writer: leans into stories, imagery and voice.
            • Dungeon GM: a game master who stays in character.

            Switch souls any time. Your conversation stays; only the personality changes from the next reply. You can also forge souls of your own. See the Souls topics.
            """),

        ["Optional Guided Chat"] = new("Optional Guided Chat",
            """
            The guided chat is completely optional. It never opens by itself and never blocks normal chat.

            To try it, click "Try a guided chat (optional)" above this window's topic list. Choose "Help me write," "Explain something" or "Make a story," then edit the sample message to suit you.

            "Use in chat" puts your message into the chat box. It doesn't send anything. Edit it again if you like and press Enter when you're ready.

            If you already have a draft or a reply is in progress, the guide keeps your work and asks you to finish or clear it first.
            """),

        // ── Chat ────────────────────────────────────────────────────────────

        ["Starting a New Conversation"] = new("Starting a New Conversation",
            """
            Click New conversation at the top of the journal, type /new, or press Ctrl+N. With the journal hidden, the + on the slim strip on the left does the same. (While a reply is being written, wait for it or stop it first.)

            The conversation you were in is saved first, and stays in your journal under the title of its first message. Documents you attached stay with that conversation; the new one starts with none.

            Each conversation is separate. TalkBuddy doesn't remember one conversation in another, except for notes you choose to keep in "What I remember."
            """),

        ["Your Journal"] = new("Your Journal",
            """
            The journal on the left holds every conversation, newest first. Everything is saved automatically.

            • Click a conversation to reopen it, exactly where you left it. You can keep talking.
            • "Search your journal" finds conversations by words in their title.
            • Right-click a conversation to Rename or Delete it.
            • Hide the journal to give the chat more room. A slim strip of dots stays for your nine most recent conversations, with + for a new one; open the journal again from that strip, or type /journal.

            Delete asks first ("Keep it" or "Delete"), then moves the conversation to the Recycle Bin, listed as "TalkBuddy chat" with its name; pictures you shared in it go with it. Changed your mind? Restore it from the Recycle Bin, and it's back in your journal the next time you open TalkBuddy.

            When you reopen an older conversation, the line under the soul's name says "from an earlier chat."
            """),

        ["Commands and Shortcuts"] = new("Commands and Shortcuts",
            """
            Type / in the chat box (or press Ctrl+K, or click the / beside the box) for the command menu, then click one:

            /picture    Paint a picture right here in the chat
            /lightbox   Open the Lightbox to make or change pictures
            /video      Open the Video Studio to make short clips
            /soul       Switch personality
            /model      Choose a model
            /memory     What I remember
            /journal    Show past conversations
            /new        Start a new conversation
            /export     Save this chat as a file
            /talk       Talk hands-free: speak, pause, and hear the answer

            You can also type a command in full and press Enter, for example /new. /picture takes a description after it: /picture a fox asleep in the snow (/pic, /paint and /draw work too). Commands work even before a chat model is chosen.

            Keyboard shortcuts:
            Enter           Send your message
            Shift+Enter     A new line without sending
            Esc             Stop listening, stop reading aloud, or stop a reply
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

            Save a conversation as a file: More menu, "Save this chat as a file" (or /export, or Ctrl+E). Choose Markdown (.md) or plain text (.txt) and where to save it. The file lists who said what, the soul, model and date, and the names of any attached documents. Pictures painted with /picture aren't in the file; they're in your album.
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

            Think, or answer right away
            When your model thinks, a "think" button with a light bulb sits beside the box where you type. Lit, the model thinks before it answers. Click it to turn thinking off, and the model answers right away: much quicker, and fine for everyday chat. Turn it back on before a tricky question, such as maths, logic, a plan or code. TalkBuddy remembers your choice.

            The button shows only when it can make a difference: the model thinks, and the chat engine can ask it not to (the built-in engine, Ollama, or a llama.cpp server; the classic engine always thinks). gpt-oss can't stop thinking completely, so it keeps its thinking short instead.

            Descriptions for pictures and videos (prompt enhancement) always skip the thinking, so they take seconds instead of minutes.

            If a model runs out of room in the middle of a thought, its thinking so far stays in the pill and TalkBuddy says plainly that no answer came, instead of showing an empty reply. See "Memory for a Conversation" and "I Ran Out of Room."
            """),

        ["Memory for a Conversation"] = new("Memory for a Conversation",
            """
            A model can only keep so much of a conversation in mind at once. This is measured in tokens (a token is roughly three quarters of a word).

            Settings, Chat, "Memory for a conversation":
            • Automatic (on by default): each time a model loads, TalkBuddy works out how much fits on your graphics card with the whole model still on it, and uses between 8,192 and 32,768 tokens. Enough for thinking models to finish, without holding the whole card when you're doing something else.
            • Turn Automatic off to choose a size yourself with the slider, from 2,048 to 65,536 tokens. Bigger remembers longer chats but uses more graphics memory, and can push part of the model off the card, which is slower.

            When a conversation grows past its memory, the oldest parts fall out of mind. Starting a new conversation gives a fresh start.
            """),

        ["What I Remember"] = new("What I Remember",
            """
            "What I remember" is a small collection of notes TalkBuddy can keep across conversations and souls. The notes stay on your computer.

            Open it with its icon at the top of the chat (the tooltip says "What I remember"), or type /memory.

            To add a note:
            • Click "New note," write a short fact or preference, then "Save note."
            • Or click "remember this" under a reply, or right-click any message (yours too) and choose "Remember this." If you selected some text first, that becomes the draft; otherwise the whole message does. Edit it before saving.

            To change or remove a note, select it, then "Save note" or "Delete note." "Discard changes" drops an edit you haven't saved, and closing with unsaved changes asks first. Deleting a note doesn't change earlier messages.

            All notes share 8,000 characters. The counter shows how much room is left for the note you're writing. Notes the model writes itself are kept short.

            Search notes sits above the list, and Search facts sits above the facts. The words you type find a saved note or fact that contains them. A shorter word matches the start of a longer one, so grid finds Gridania. When you ask in chat, a note that shares a word with the question comes along before the newest notes.

            To save a fact, choose Facts. Write who it is about (it starts as "you"), what kind of fact it is, and the fact itself. You can keep their words too. "I live in Gridania" and "I'm from Ul'dah" stay as two facts. "This used to be true" keeps that value behind the current one. "Keep this in mind every chat" is for a name, or for how you like to be talked to. If a soul is active, you can keep a fact for that soul only. "Forget this fact" removes one, and the value it replaced becomes current again. "Forget all facts" asks you to press it again. Notes stay. "Remember this" still saves a note. A note stays a note.

            Suggestions stay off until you turn on Suggest facts from what I say (Settings, Privacy and help). After a reply, TalkBuddy can offer a fact from your own words, such as where you live, where you are from, your name, or something you prefer. On a message that reader misses, the loaded chat model can be asked for a few more, every few of those messages. The reply is already on screen. A story, a scene, or a character's line is left alone. The offer waits in What I remember. Nothing is saved until you accept it. Skip drops it. Accept saves it the same way as a fact you write. Remember this still saves a note.

            How TalkBuddy uses them: when Use what I remember is on (Settings, Privacy and help), saved notes and the facts that fit what you just asked go with your newest message. A few recently saved facts come along too. Facts you keep in mind every chat are added to the outgoing prompt. The soul's saved prompt is unchanged. Older values stay out until you ask about them, for example "where did I live." A fact kept for one soul is used only while that soul is talking. They stay on this computer. Turn the switch off and a chat leaves them out. With Tools on and a workspace chosen, you can still ask TalkBuddy to save a note or to read the notes. Viewing and editing needs no model and no Tools.
            """),

        ["Attaching Documents"] = new("Attaching Documents",
            """
            Click "Attach" in the message box, or drop documents onto the chat. TalkBuddy reads PDF, Word (.docx) and plain text files such as .txt, .md, .csv, .json, .log, .xml or .yaml. Older .doc files need saving as .docx first.

            Then ask about them: "When is the meeting?" or "Summarize the key points." Tools and a workspace are not needed.

            Limits, shown in the document list:
            • Up to 3 documents per conversation, each 20 MB or smaller.
            • Up to 8,000 characters of their text in total (about three or four pages), in the order you add them. Long documents show how much was included.
            • Scanned PDFs that are only pictures need text recognition (OCR) first.

            Everything is read on this computer, and "Cancel reading" stops a slow one. The included text is saved with the conversation, so reopening it works even if the original file has moved. "Remove" stops including a document in future replies; it doesn't erase what was already said. A new conversation starts with no documents.
            """),

        ["Showing Pictures to Your Model"] = new("Showing Pictures to Your Model",
            """
            Some chat models can see pictures: ask what's in a photo, read a screenshot's error message, describe a drawing, or compare two pictures.

            How to show one
            • Click "Attach" in the message box and pick a picture, or drop pictures onto the chat.
            • Or paste one: take a screenshot with Windows key + Shift + S, then press Ctrl+V in the message box.

            The pictures wait above the box as small thumbnails (the cross removes one), then go with your next message. You can send a picture with no words at all, or ask something about it. Up to 4 pictures fit in one message. "try again" and "edit" keep the message's pictures.

            Which models can see
            A model sees with its picture reader: a separate file with "mmproj" in its name, kept in the same folder as the model. Models that can see usually offer one beside the model download. TalkBuddy finds it by what's inside, so its file name doesn't matter. If the model has none, TalkBuddy says so when you add a picture. For many models that can see (Qwen3.5, Qwen3-VL, Qwen2.5-VL, Gemma 3 and Gemma 4) it also offers "Get it": the online helper fetches the picture reader made for that kind of model and saves it beside your model, named after it. Models built on one of those (fine-tunes) usually work with it too. Then show your picture again.
            • The built-in engine starts the picture reader the first time you send a picture (a few seconds, once), so it only uses graphics memory when you use it.
            • Ollama: models with "vision" among their abilities can see.
            • A llama.cpp server: started with its picture reader (--mmproj).
            • The classic engine can't show pictures to a model.

            Good to know
            • TalkBuddy keeps its own smaller copy of each picture, saved with the conversation, so the original can move. Deleting the conversation deletes the copies; your own files are never touched.
            • Each picture costs some conversation memory and a moment to look at, so the model is shown the newest 4 pictures in a conversation; older ones are mentioned, not shown again.
            • Like everything in TalkBuddy, pictures never leave your computer.
            """),

        // ── Voice ───────────────────────────────────────────────────────────

        ["Talking with Your Voice"] = new("Talking with Your Voice",
            """
            You can talk to TalkBuddy instead of typing. Everything happens on this computer; your voice never goes anywhere.

            1. Click the microphone beside the message box. With Gentle animations on, a ring around it grows and shrinks with your voice.
            2. Say what you'd like.
            3. Click the microphone again. TalkBuddy writes down what you said, usually within a second or two.

            Your words appear in the message box (after anything already there) so you can fix anything before pressing Enter. If you'd rather they were sent straight away, choose "Send them" in Settings, Voice, "After I speak."

            Esc stops listening without keeping anything. TalkBuddy listens for up to two minutes at a time, then writes down what it heard.

            Tips:
            • Speak at a normal pace, a little closer to the microphone than usual.
            • In a noisy room, or if it mishears your accent, choose the Accurate one under Settings, Voice, "Listening model." The online helper's Voice card adds it ("Also get the accurate listening model").
            • Talking needs the voice files first: the online helper's Voice card downloads them once (about 225 MB).

            Hands-free conversation
            Talk back and forth without touching anything: type /talk (or pick "Talk hands-free" in the / menu), or choose "Talk hands-free" in Settings, Voice, "After I speak" so the microphone always starts one.
            1. Just speak. When you pause for about a second and a half, your words are sent.
            2. The reply is read aloud. The microphone stays closed meanwhile, so TalkBuddy never hears itself.
            3. Then it listens again. The microphone stays lit for as long as the conversation lasts.

            Click the microphone to end it (words you've already said are still sent), or press Esc. It also ends after about 20 seconds with nothing said.

            How it knows you've finished: it keeps measuring how loud the room is on its own, and only sound clearly above that counts as speech, so a fan, air conditioning or rain doesn't fool it. Short bangs (a cough, a door) don't count either, and sounds Whisper writes down as sounds rather than words are dropped. It can't tell your voice from a TV's or someone else's, though: with a TV on or people talking nearby, it may keep listening, so each turn ends after 30 seconds at most. A headset helps in a busy room.
            """),

        ["Hearing Replies"] = new("Hearing Replies",
            """
            TalkBuddy can read its replies aloud in a natural voice, made on this computer.

            • Click "listen" under any reply to hear it. It turns into "stop" while it reads.
            • To hear every reply as it arrives, turn on "Read replies aloud" in Settings, Voice. TalkBuddy starts speaking after the first sentence, while the rest is still being written.

            Code is never read out (TalkBuddy says there's some code on screen instead), links are called "a link," and emoji are skipped.

            Stop, Esc, a new conversation, or clicking the microphone all stop the reading.

            Voices: each soul can have its own voice (choose it in the Souls window, with a Listen button to hear it say hello). Souls without one use the voice in Settings, Voice, which has its own Listen button and the speaking speed. There are over twenty English voices, American and British.
            """),

        // ── Souls ───────────────────────────────────────────────────────────

        ["What Are Souls?"] = new("What Are Souls?",
            """
            Souls are personalities for TalkBuddy. Each one tells the model who to be: its name, how it talks, what it focuses on and what to be careful about.

            TalkBuddy comes with eight:
            • TalkBuddy: friendly, curious, honest. The baseline.
            • Gentle Guide: patient, clear and warm, made for first-time AI users.
            • Creative Writer: leans into narrative, imagery and voice.
            • Code Buddy: terse and practical, working code first.
            • Dungeon GM: stays in character, with improv energy.
            • Miss Fae: warm and direct, prose over bullet points.
            • Clyde: direct, curious and honest about what it doesn't know.
            • Blank Slate: no personality at all, just the model.

            Each soul has its own glow colour, which tints the orb and the light behind the window, and all but Blank Slate have their own voice for reading replies aloud.
            """),

        ["Switching Souls"] = new("Switching Souls",
            """
            Click the name at the top of the window, then the soul's name in the card that opens (or type /soul). The picker lists your FAVORITES first, then EVERYONE, with a search box; "talking now" marks the current soul.

            One click switches. Your conversation stays; the new personality takes over from the next reply.

            Click the star beside a soul to make it a favorite. "Make or change souls" at the bottom opens the Souls window.
            """),

        ["The Souls Window"] = new("The Souls Window",
            """
            The Souls window is where you look after your souls. Open it with "Souls" on the left, from the More menu, or with "Make or change souls" in the soul picker. It's an ordinary window, so the chat stays usable beside it.

            The library is on the left, with "Search souls." Click a soul to open it on the right, where you can:
            • Change its name, its one-line description, who made it, and its glow colour.
            • Choose its voice, with Listen to hear it.
            • Shape its personality with traits (see "Forging a New Soul").
            • Edit exactly what TalkBuddy is told, under "What TalkBuddy is told (you can edit this)."
            • Click "Say hello" for a short typed greeting from the loaded model, to get a feel for it.
            • Save: "Save soul" for a new one, "Save changes" for your own, "Save as my copy" for one that came with TalkBuddy. "Undo changes" appears once you've changed something.
            • "Talk with" (or "Save and talk with") switches to it and closes the window.
            • Favorite it, or lock it so it can't be deleted by accident.

            "Import a soul file" adds a .md soul file someone shared with you. If you close with unsaved changes, the window asks first.

            The souls that come with TalkBuddy are protected: saving changes to one makes your own copy, named "(custom)," so the original stays safe. Deleting a soul you made asks first, then moves its file to the Recycle Bin.
            """),

        ["Forging a New Soul"] = new("Forging a New Soul",
            """
            The first card in the Souls window, "Forge a new soul," starts a brand-new personality from rolled traits. "Soul Forge" in the More menu goes straight there.

            The traits: archetype, tone, favorite subject, two quirks, way of speaking, how much they say, a backstory and a name style.

            • Click the dice beside a trait to roll just that one.
            • Click the pin beside a trait to keep it while you roll the rest.
            • "Roll everything" rolls every trait that isn't pinned.
            • Pick one of the eight glow colours.

            As you roll, the words TalkBuddy is told are rewritten to match. Once you type over those words yourself, rolling leaves them alone; "Rewrite from personality" brings the traits back in.

            Try it with "Say hello," then save it. Souls written by hand show "Shape with the forge" if you'd like the forge to give them traits.
            """),

        ["Binding a Soul to a Model"] = new("Binding a Soul to a Model",
            """
            Some souls shine with a particular model. You can pair them so choosing the soul always brings its model.

            1. Choose the soul and the model you want together.
            2. Click the name at the top, then "Always use this model with" and the soul's name, at the bottom of the card.

            From then on, choosing that soul loads its model, and the bottom of the journal says "Pinned to" and the model's name. (If something is busy when you switch, TalkBuddy says the model needs picking again once it's done.)

            To undo the pairing, choose that soul and model, open the card again and click "Stop always using this model with" the soul.
            """),

        // ── Pictures ────────────────────────────────────────────────────────

        ["The Lightbox"] = new("The Lightbox",
            """
            The Lightbox is where TalkBuddy makes and changes pictures. Open it with "Pictures" on the left, /lightbox, or Ctrl+I. It works entirely on this computer.

            Its tabs:
            • Create: a brand-new picture from a description.
            • Restyle: change the look of a whole photo (time of day, weather, style).
            • Erase: paint over part of a photo to remove or change it; the rest stays exactly as it was.
            • Instruct: type a change as an instruction, like "make it night." Needs an edit model.
            • Enhance: make a picture bigger with real new detail (fur, skin, leaves). Nothing to type. Needs RelayVSR.

            Around the picture:
            • The album runs down the left side: your newest pictures and video clips (clips have a small play mark), the album icon for the whole album, and + to open a photo to edit.
            • "Painting with" at the top shows the picture model. Click it to choose one or see what it needs.
            • "Video" at the top right opens the Video Studio.
            • "Simple" at the top left hides the Advanced options for a cleaner screen.
            • Under the prompt: "history," "keep prompt," "library," "styles" and "polish." Beside it: Advanced (size, sampler, seed and more) and Develop.

            Under a finished picture: "Edit this picture," "Bring to life" (the Video Studio opens with the picture) and "Ask about it" (the picture goes into your chat message). After an edit: "Show before," "Edit this result," "Bring to life" and "Ask about it." The floppy disk on the print saves a copy somewhere else.

            Pictures need their own model, separate from chat models. See "Choosing a Picture Model." A graphics card makes a very big difference: a picture takes seconds on a good card and minutes without one.
            """),

        ["Choosing a Picture Model"] = new("Choosing a Picture Model",
            """
            Click "Painting with" at the top of the Lightbox. "Choose a picture model" lists your models (with favourites, and how each fits your graphics card). "Add model" copies a .safetensors or .ckpt file into your picture models folder, and the refresh button looks for new models and VAE files.

            Picture models are large files (2 to 20 GB), usually .safetensors or .gguf. Popular families:
            • Stable Diffusion 1.5: older, light, runs almost anywhere.
            • SDXL (and Pony, Illustrious): sharper, 1024 pixels, needs more memory.
            • Z-Image Turbo, FLUX and FLUX.2 klein: newer, very good, fast with few steps.
            • FLUX.3 Klein (and Klein Base): Black Forest Labs' newest, small (about 3.5 to 6 GB as .gguf) and good at following descriptions and at edits; Klein needs 16 steps, Klein Base 20. It reads with Qwen3-VL 4B and develops with the FLUX.2 VAE (the same helper files as Krea 2's reader and FLUX.2's VAE). It comes with BFL's own licence: read it on the model's download page.
            • Fibo 2.0 (Dev and Edit Turbo): Bria's model, good at following long, exact descriptions. Dev paints and edits (20 steps); Edit Turbo only edits, in 4 steps (use it in the Instruct tab). It reads with Qwen3-VL 4B and develops with the FLUX.2 VAE; to edit with a .gguf text encoder it also needs that encoder's picture reader (the Instruct tab offers it). Non-commercial licence: read it on the model's download page.
            • Krea 2 (Raw and Turbo): a big model with a natural, photographic look. Turbo needs only 8 steps. Krea 2 comes with Krea's own community licence: read it on the model's download page.
            • MOSS-Image: good at lettering and signs inside the picture.
            • Ming-Image (0.1 and 0.2 Design): stickers, logos and designs with see-through backgrounds (saved as PNG with the background clear), 12 steps. It needs its own VAE, its own text encoder (Ling-mini-2.0, about 10 GB as .gguf; use the one made for the same version, 0.1 or 0.2) and Ling's word list (tokenizer.json). The online helper can fetch the VAE and the word list; get the text encoder from the model's page. MIT licence.
            • Anima (and models built on it): anime and illustration, small and quick (about 4 GB). Turbo needs about 10 steps. Anima comes with a non-commercial licence: read it on the model's download page.
            • Qwen-Image 2.1 (and Turbo): good at text inside the picture and at following long descriptions; Turbo needs only 8 steps. It reads with Qwen3-VL 8B and needs its own VAE (the first Qwen-Image's doesn't fit). Its licence is for research: read it on the model's download page.
            • Ideogram 4.6: strong at lettering and layouts, 12 steps. It reads with Qwen3-VL 8B and develops with the FLUX.2 VAE. Ideogram 4 (the older one) comes as two files, the model and its "uncond" half: keep both in your picture models folder and choose the main one. Both are non-commercial.
            • HiDream-O1: one file with everything inside (it paints in pixels, so it needs no helper files). The Dev version is quicker (28 steps) and writes words on signs well.
            • MiniMax H3 Image and P-H3 Image: very big (8 to 22 GB, plus a big text encoder), quick in 6 to 8 steps. Each needs its own VAE, and reads with Qwen3-VL 32B, or with Qwen3-VL 4B plus the P-H3 text connector (put the connector in your text encoders folder; TalkBuddy finds it).
            • Qwen-Image-Edit, FLUX Kontext, FLUX.2, FLUX.3 Klein, Fibo 2.0, Qwen-Image 2.1, Ideogram 4.6 and the H3 models: also follow instructions in the Instruct tab. Ideogram 4.6 needs picture engine build 1218 or newer to edit (an older build reads it as Ideogram 4: its lettering comes out less clean and it ignores the picture; the Lightbox says so and waits). When Stay completely offline is off, the Lightbox can open the online helper's Picture engine card, and nothing downloads until Check for newer is pressed there. If TalkBuddy can't tell the engine's build, it still tries the edit and says so. HiDream-O1 can't edit with the picture engine yet. For editing with a .gguf text encoder, Qwen-Image 2.1, Fibo 2.0 and the H3 models also need its picture reader (an "mmproj" file) beside it; for Qwen-Image 2.1 and Fibo 2.0 the Instruct tab says so and offers it.

            The newest families (FLUX.3, Fibo 2.0, Krea 2, MOSS-Image, Ming-Image, Qwen-Image 2.1, Ideogram, HiDream-O1 and the H3 models) need the built-in picture engine; the classic engine doesn't know them. TalkBuddy never downloads these models' own files: their licences ask you to read and accept them on the model's page. The online helper can fetch the helper files that are free to share, such as Qwen3-VL 8B.

            What it needs
            Some newer models need helper files: a text encoder (CLIP, T5 or a language model such as Qwen3) and a VAE. MOSS-Image also needs its language model's word list (a small tokenizer.json); there's no box for it, TalkBuddy finds it in your text encoders folder. TalkBuddy looks inside each file to tell what it really is, whatever it's called, and picks matching ones from your folders. Under "What it needs," each helper file gets a row:
            • A tick: the right file is there.
            • A cross: it's missing ("not in your folder yet"), or the file chosen is something else, and the row says what that file really is and which model it's made for.
            Models with everything built in are "ready to use," and when nothing is missing it says "Everything it needs is here." The VAE, CLIP-L, CLIP-G, T5-XXL and LLM boxes let you choose by hand.

            Get it: when the online helper is installed (and "Stay completely offline" is off), a row that's missing its file has a "Get it" button. It opens the helper with a downloader ready for exactly that file; nothing downloads until you press Download there. Come back to the Lightbox and it finds the file by itself.

            "Low VRAM" on the same card splits a big model between the graphics card and main memory: slower, but bigger models fit.

            "Best settings for this model" (in Advanced) sets size, steps and the rest to suit the model's family. This also happens by itself when you pick a different model.

            Folders: Settings, Pictures, "Picture models," and "Extras (optional)" for styles, VAEs, text encoders and ControlNet models.
            """),

        ["Your First Picture"] = new("Your First Picture",
            """
            1. Open the Lightbox and make sure a model is chosen under "Painting with."
            2. On the Create tab, describe the picture: "a cozy log cabin in the snow, warm light in the windows, pine trees."
            3. Optional: open Advanced and, under "Things to avoid," list what you don't want. The quick chips "Quality," "No text," "Hands" and "NSFW" add common ones.
            4. Click Develop. You'll see each stage and, with the built-in picture engine, a preview that sharpens as it goes. Develop turns into Stop while it works.
            5. The finished picture is saved to your album automatically. The floppy disk on the print saves a copy somewhere else.

            Tips:
            • Describe lighting, mood and style, not just the subject. With an older SD 1.5 or SDXL model, keep it to about 50 words with the subject first; see "How Long Should a Description Be?"
            • Click Develop again for a different picture each time (as long as the seed is -1, as it starts).
            • "polish" lets the chat model expand a short description first. See "Prompt Enhancement."
            • "history" brings back prompts you've used ("Use this prompt"); "keep prompt" saves this one to your "library," where you can mark favourites.
            """),

        ["Picture Size and Shape"] = new("Picture Size and Shape",
            """
            Open Advanced to set the size. Under "Shape": Square (512 × 512), Portrait (512 × 768), Landscape (768 × 512), Wide (896 × 512) and "1024 square." Width and Height set any other size. Each model has sizes it was trained for: SD 1.5 suits 512 to 768, while SDXL, FLUX, Z-Image, Qwen-Image, Krea 2, MOSS-Image and Anima suit 1024. "Best settings for this model" keeps your shape and sets the size the model likes.

            Quick settings:
            • Speed: 512 pixels, 15 steps, the fastest look.
            • Quality: 768 pixels, 30 steps, more detail.
            • Small: 512 pixels, uses the least graphics memory.

            Bigger pictures take longer: 1024 pixels takes about four times as long as 512. Try ideas small, then make the keeper big, or make a finished picture bigger afterwards (see "Making a Picture Bigger").

            Also in Advanced: steps, "Follow the prompt (CFG)," the sampler, the seed, "Karras noise schedule" (often sharper), "Extra detail pass (Hires Fix)" (makes the picture, enlarges it and refines it: sharper, about twice as slow; Create only), "Guide with a picture (ControlNet)" (the ControlNet model must match the picture model's type), and "Reset to defaults."

            When you change a photo, the shape always follows the photo, and "Edit size" sets its longer side to 512, 768 or 1024.
            """),

        ["Making a Picture Bigger"] = new("Making a Picture Bigger",
            """
            "Make it bigger," under a finished picture in the Lightbox, makes a copy twice or four times as big. It doesn't just stretch the picture (that only blurs it): an upscaler fills in sharp new detail, such as fur, leaves and lettering. The bigger copy is a new picture in your album, and your original stays as it was. You can also right-click a picture in the Album, "Make it bigger"; its "With new detail" choice opens the picture in the Lightbox's Enhance tab.

            Choose "Twice as big" (a 1024 picture becomes 2048) or "Four times as big" (4096). Both take about the same time: around 20 seconds for a 1024 picture on a recent graphics card, and about a minute for a 2048 one. Without a graphics card (or when it's full) the processor does it, which can take 10 minutes or more for a big picture. Press Stop under the picture to stop. Pictures up to 2048 pixels across can be made bigger. Big pictures make big files: four times a 1024 picture is about 20 MB, and four times a 2048 one (8192 pixels across) about 60 MB.

            The first time, TalkBuddy needs an upscaler file. With the online helper installed, "Get the upscaler" in the menu fetches Real-ESRGAN (about 70 MB) and puts it in the right folder. Otherwise, put an ESRGAN upscaler (.safetensors or .pth) in the "Upscale" folder next to your picture models folder; "Open the upscaler folder" in the menu opens it. With more than one upscaler there, the menu lets you choose (an anime upscaler suits drawings).

            This is different from "Extra detail pass (Hires Fix)" in Advanced: Hires Fix makes a new picture bigger while it's being painted, which takes longer and can change small details. "Make it bigger" works on any finished picture, even a photo, and keeps it exactly as it was, only bigger and sharper.

            For real new detail rather than sharpness, the same menu has "with new detail" choices, which use Enhance (see "Enhance: Adding Real Detail").
            """),

        ["Enhance: Adding Real Detail"] = new("Enhance: Adding Real Detail",
            """
            Enhance makes a picture bigger and paints in real new detail: single hairs in fur, the texture of skin, leaves and fabric. "Make it bigger" sharpens what's already there; Enhance adds what was never in the picture. It uses RelayVSR, a free model (Apache-2.0 licence) that runs on this computer, and it reads no description, so there's nothing to type.

            Open the Enhance tab in the Lightbox, choose a picture ("Choose photo," the + in the album, or drag one onto the frame), choose "Twice as big" or "Four times as big," then press Enhance. You can also start from "Make it bigger" under any finished picture: its "with new detail" choices open the picture in the Enhance tab and enhance it straight away.

            "How much new detail" goes from Gentle to Full. Full adds all it can; gentler keeps closer to the original. Enhance can change small things a little, such as eyes or lettering, and it can add detail to a background that was meant to be blurry, so press "Show before" to compare. It shines on real textures: fur, skin, hair, fabric, leaves. For paintings, drawings and soft, dreamy pictures, "Make it bigger" is often the better choice. The enhanced copy is a new picture in your album, and your original stays as it was. Its file name ends in "enhanced."

            Sizes: results can be up to 4096 pixels across, so pictures up to 1024 pixels can be made four times as big, and up to 2048 twice. A bigger picture is made smaller first, so its result still fits.

            Speed: on a recent graphics card, a 512 picture takes under 10 seconds and a 1024 picture about 15 to 20. Enhance needs a lot of graphics memory (about 14 GB for a 4096 result), so the chat model rests while it works when the two don't fit on the card together, and comes back when the Lightbox closes. NVIDIA cards borrow system memory when they run short, which is slower but works. It needs the picture engine (online helper, Picture engine card). Press Stop to stop.

            The first time, Enhance needs RelayVSR's two files (about 5.3 GB together). With the online helper installed, "Get RelayVSR" in the Enhance tab fetches both and puts them in the right folder. Otherwise, put them in the "Upscale" folder next to your picture models folder (the tab's "Open the upscalers folder" opens it): the model (relayvsr_x4_int8_convrot.safetensors) and its flash VAE (relayvsr_flash_vae_x4_fp32.safetensors), from Comfy-Org/RelayVSR on Hugging Face.
            """),

        ["Changing a Photo"] = new("Changing a Photo",
            """
            Choose a tab (Restyle, Erase or Instruct; Enhance has its own topic, "Enhance: Adding Real Detail"), then "Choose photo," the + in the album, or drag a photo (PNG, JPG, WEBP or BMP) onto the picture. You can also click "Edit this picture" under anything you've made. In these tabs, Develop becomes "Apply edit."

            Restyle changes the whole photo. "How much to change" sets how far it may stray, from Subtle to Reimagine: low keeps the photo, high reimagines it. Describe the result you want.

            Erase changes only what you paint. Paint with the brush (set its size; right-click or the eraser takes paint away; Undo and Clear help too), then:
            • With "Remove what I paint" on, the painted part is removed and filled from its surroundings.
            • With it off, the painted part is changed but kept, like recolouring an outfit.
            "How much to change the painted area" sets how far it may change. Everything you didn't paint comes back untouched, at full size.

            Instruct follows a written instruction such as "make it night" or "give him a red scarf." It needs an edit model (Qwen-Image-Edit, FLUX Kontext, FLUX.2 or FLUX.3 Klein); classic SD and SDXL models can't do it, and the Lightbox says so.

            "Show before" flips between the original and the result ("Show after" flips back). "Edit this result" uses the result as the new starting photo for another change. The × beside the photo stops editing it.
            """),

        ["Pictures in Chat"] = new("Pictures in Chat",
            """
            Type /picture followed by a description, right in the chat:

            /picture a red fox reading a book by a campfire

            (/pic, /paint and /draw work too.) TalkBuddy paints it with the picture model you used last in the Lightbox, using that model's best settings and a new seed each time (the Lightbox's Advanced settings aren't used). It shows a preview as it develops and puts the finished picture in the conversation. Click the picture to open it, or right-click it for "Show in folder."

            The picture is saved with the chat and in your album, and clicking it in the Lightbox album brings its description back.

            No chat model is needed for this, only a picture model. If you haven't chosen one yet, open the Lightbox once and pick one. Stop works while it paints, and "try again" under your message paints a new one.

            The description can be improved before painting. See "Prompt Enhancement."

            Or just ask
            You can also ask in your own words: "Could you draw me a lighthouse at dawn?" or "Paint a picture of a cozy cabin in the snow." The soul answers, writes its own description, and the picture follows its reply, painted with the same picture model. It's the soul's own idea of your request, so it may add a touch of its taste.

            • It listens for words like draw, paint, picture, image, sketch, illustration or portrait. If it just talks about the picture instead, ask again with one of those words, or use /picture.
            • It needs a chat model that can use tools (most newer ones can), with the built-in engine, Ollama or a llama.cpp server. The classic engine can't.
            • Settings, Pictures, "Let the soul paint when you ask" turns it off. /picture always works.
            • "try again" under your message asks again, and a new picture is painted.
            """),

        ["Prompt Enhancement"] = new("Prompt Enhancement",
            """
            Short descriptions often make plain pictures. TalkBuddy can ask the chat model to expand yours with detail about light, setting and style before it paints or films.

            Settings, Pictures, "Prompt enhancement for /picture and videos" chooses who writes it:
            • Off: /picture and the Video Studio use your words exactly as typed.
            • By the soul: the soul you're talking with rewrites the description in its own way. Results vary with its personality, which can be half the fun.
            • Professional: a neutral writer expands it the same way, whoever you're talking with.

            Where it's used:
            • /picture in chat: the finished picture shows your words, and under them the description it was painted from.
            • The Lightbox: the "polish" button under the prompt rewrites what's in the box when you click it. It follows the same setting: the soul when it's "By the soul," otherwise the neutral writer (even when the setting is Off, because clicking the button is asking for it). The new description goes into the box, so you can read it, change anything, then Develop. If you type in the box while it's being written, your version is kept.
            • The Video Studio: see below.

            The length suits the picture model: about 50 words for older Stable Diffusion 1.5 and SDXL models, with the most important things first, and up to 80 for newer ones such as FLUX, Z-Image and Qwen-Image. If a description for an older model runs long, TalkBuddy ends it at the last sentence that fits. "How Long Should a Description Be?" explains why.

            Writing one takes a few seconds with a graphics card. On a computer without one it can take a minute or more, and TalkBuddy waits as long as the chat model keeps writing. Thinking models skip their thinking for it, because a description doesn't need it (with thinking, the same description took up to a minute). Only the classic engine still thinks first, which is slower but works the same.

            In the Video Studio
            Video models gain the most, because they follow a detailed description, told in order, far better than a short idea. The writer describes the subject and how it looks, what happens step by step, the setting, the camera and the light, in 80 to 120 words, and keeps animals looking like real animals. A small sparkle note beside "What happens?" shows when it's on.

            Each take shows the description it was filmed from, and "Reuse words" puts it back in the box so you can change it. Descriptions of 60 words or more count as already detailed and are filmed exactly as written, so your own long descriptions, or a reused one you've edited, are never rewritten again. Filming the same words again reuses the last description.

            It needs a chat model. If the chat model is resting to make room for pictures or video, it wakes for a moment to write. If no chat model is loaded, or the chat model goes quiet for a minute (three minutes before its first word), TalkBuddy uses your own words and says so. To stop sooner, click "stop polishing" in the Lightbox (your words stay in the box), or Stop in chat or the Video Studio.
            """),

        ["How Long Should a Description Be?"] = new("How Long Should a Description Be?",
            """
            You may have been told to keep picture prompts under about 50 words. That was good advice for older models, and it still is for them, but not for every model.

            Why some models stop listening
            A picture or video model doesn't read your words directly. A smaller "reader" (its text encoder) turns them into something the model understands first, and how much that reader takes in at once depends on the model:
            • Stable Diffusion 1.5 and SDXL (including Pony and Illustrious, which read tags; see "Tag Style Models") use a small reader called CLIP. It takes in about 75 word pieces at a time, roughly 50 words. Longer descriptions are read in chunks, so nothing is thrown away, but words past the first 50 or so count for less, and the first words count most.
            • FLUX, SD3, Z-Image, Qwen-Image, FLUX.2, FLUX.3, Fibo 2.0, Krea 2, MOSS-Image, Ming-Image, Ideogram, HiDream-O1 and the H3 models use much bigger readers that take in hundreds of words. They learned from long, detailed descriptions, so extra detail helps.
            • Video models (Wan, LTX, HunyuanVideo) use big readers too, and do best with a full paragraph of 80 to 200 words.

            What this means for you
            • With an SD 1.5 or SDXL model, keep to about 50 words and put the most important things first: "a red fox asleep in fresh snow, soft dawn light, pine forest," not a sentence about the light before you get to the fox.
            • With newer picture models and with video, write as much as you like. For video, describe how everything looks, then what happens, in order.
            • Prompt enhancement does this for you: about 50 words for SD 1.5 and SDXL, up to 80 for newer picture models, and 80 to 120 for video. TalkBuddy works out which kind of model you have from the file itself, and after "polish" the Lightbox says when a model reads only about 50 words.

            Too many things, not too many words
            Even models that read long descriptions get confused by too many separate things: several people or animals, lots of colours to place, or more actions than a clip of a few seconds can hold. Details then land on the wrong thing (the red hat ends up on the wrong person) or get left out. More words about one subject help; more subjects make it harder. For a short clip, one or two actions is plenty.
            """),

        ["Tag Style Models"] = new("Tag Style Models",
            """
            Some picture models learned from pictures labelled with short tags rather than sentences: Pony, Illustrious, NoobAI and the many models built on them, and Anima. They paint best from a list such as "1girl, red scarf, smile, snowing, outdoors", with the quality words they were trained on in front.

            How you can tell
            When one of these models is picked, a small green "Tag style model" badge sits above the prompt in the Lightbox. Point at it to see the model's quality words. Older SD 1.5 and SDXL models show a grey "Short prompts" badge instead (see "How Long Should a Description Be?"), and models that read long descriptions show nothing. Pony, Illustrious and NoobAI files are all built like SDXL, so TalkBuddy tells them apart by a few of the numbers inside the file, not by the file's name.

            Quality words
            • Pony: score_9, score_8_up, score_7_up (and score_6, score_5, score_4 to avoid).
            • Illustrious and NoobAI: masterpiece, best quality, newest, absurdres, highres, safe.
            • Anima: masterpiece, best quality, score_7, safe (Anima Aesthetic leaves out the score words).
            Click the badge and "Add its quality words" to put them in front of your prompt. If "Things to avoid" (in Advanced) is empty, the model's usual words to avoid go there too.

            Polish and /picture write tags
            With a tag style model, "polish" in the Lightbox and prompt enhancement for /picture write a tag list in the order these models learned: who or what is in the picture (1girl, 1boy, or "no humans" for animals and places), then how it looks, the pose, the setting, the light and the style, with the quality words first. When a soul paints in chat, it writes tags too. With prompt enhancement off, /picture still puts the quality words in front of your own words.

            Brackets and braces
            No model needs its prompt in braces such as {red cup}. Braces come from NovelAI's website and some add-ons; TalkBuddy's engines read them as ordinary letters, so leave them out. Round brackets with a number, such as (red scarf:1.3), make one thing count more or less. They work, but use them sparingly (Anima needs bigger numbers, such as (chibi:2)).

            When TalkBuddy guesses wrong
            Click the badge and choose what the model really reads: Pony tags, Illustrious or NoobAI tags, Anime tags, Anima tags, Short prompts or Descriptions. TalkBuddy remembers the choice for that model file. "Let TalkBuddy tell" goes back to its own guess.

            NoobAI v-pred
            Some NoobAI models are "v-prediction" models. TalkBuddy notices and tells the built-in picture engine, and picks NoobAI's own settings (Euler, CFG 4.5, 28 steps). The classic picture engine can't paint with them; the Lightbox says so under "What it needs."
            """),

        ["Your Album and Seeds"] = new("Your Album and Seeds",
            """
            Every picture you make is saved automatically to your album folder (Settings, Pictures, "Album"; leave it empty for TalkBuddy's own folder). The rail down the left of the Lightbox shows the newest seven; the album icon at its top (also in the More menu, "Album") opens the whole album. Point at a picture to see its description, date and model.

            The Album window shows everything, newest first, under Today, Yesterday, Earlier this week, and then by month. More appear as you scroll. Show All, only Pictures, only Clips, or your Favorites. Point at a picture for its buttons: the star keeps it as a favorite, the chat bubble puts it in your chat message so you can ask the model about it, and the bin moves it to the Recycle Bin (you can bring it back from there). Right-click for the same, "Show in folder," for a picture "Make it bigger" (with "Enhance in the Lightbox" for real new detail), and for a clip "Save as MP4." Click a picture to open it in the Lightbox, or a clip to open it in the Video Studio. "Open folder" opens the album folder itself.

            Finding a picture's file: under a picture in the Lightbox, "Show in folder" opens File Explorer with that picture selected. Right-clicking a picture on the Lightbox's rail, in the Album or in a chat does the same.

            Click a picture in the album to bring it back along with its description and things to avoid. TalkBuddy also shows how it was made: the seed, size and steps. Video Studio clips are saved in the same folder and show in the album too, with a small play mark: click one and it opens in the Video Studio as a take, ready to play or continue.

            Seeds: every picture starts from a number called a seed. The same model, description, settings and seed give the same picture again. The seed normally starts at -1, which means a new one each time, so that picture can't be made again exactly. To be able to repeat or vary a picture, put a number of your own (any number, like 1234) in Advanced, "Seed," before you Develop. Then change the description a little for variations, or set the seed back to -1 for something new each time.
            """),

        ["Styles and VAEs"] = new("Styles and VAEs",
            """
            Styles (LoRAs) are small add-on files that teach a picture model a look or subject: watercolour, pixel art, a particular character, better hands. The online helper's downloader puts them in the right place; otherwise put them in your styles folder (Settings, Pictures, "Extras (optional)," "Styles (LoRA)"), click "styles" in the Lightbox and, in "Blend in styles," choose some, set their strength and click "Use these styles." Around 0.5 is subtle, 1.0 is full; too many at once, or too strong, can look strange. A style must match the model's family (an SDXL style for an SDXL model). Once chosen, the button shows how many, and their names appear beside it.

            A VAE "develops" the finished picture, setting its colour and fine detail. Most models have one built in. Some need a separate one (FLUX, Z-Image, Qwen-Image, Krea 2, MOSS-Image, Anima, Ideogram and the H3 models), and TalkBuddy picks a matching one from your VAE folder automatically. To choose yourself, use the VAE box under "Painting with" ("None" uses the model's own). If pictures look washed out or muddy, an older SD 1.5 model may want an outside VAE.
            """),

        ["Pictures and Chat Together"] = new("Pictures and Chat Together",
            """
            Chat models and picture models both want room on your graphics card. When there isn't room for both, TalkBuddy pauses the chat model while painting. After /picture it comes back straight away; after the Lightbox, it comes back when you close the Lightbox or send your next message. That first reply can take a moment longer.

            Settings, Pictures, "Pause the chat model while painting":
            • Automatically: pause only when the two won't fit together, or when Low VRAM is on.
            • Always: always make room first. Safest on smaller cards.
            • Never: keep the chat model loaded. Pictures may be slower.

            Two picture engines: the built-in picture engine (installed by the online helper) runs beside TalkBuddy and is the default once installed; if it ever runs out of memory, TalkBuddy keeps running. "Use the classic picture engine" runs pictures inside TalkBuddy instead, with no extra install. The classic engine's very first picture on a new graphics card takes a minute or so while the card's driver gets ready, and it shows no preview while painting.
            """),

        // ── Video ───────────────────────────────────────────────────────────

        ["Video Studio"] = new("Video Studio",
            """
            The Video Studio makes short clips, all on this computer. Open it with "Video" on the left, from the More menu, by typing /video, with "Video" at the top of the Lightbox, or with "Video Studio" under a finished picture (that picture becomes the start).

            Four kinds of clip, as tabs at the top:
            • Describe: a clip from words alone ("a paper lantern drifts up over a lake at dusk").
            • From a picture: brings a picture to life. Click a picture in the album on the left, or open one with +.
            • First and last: click First, then Last, and pick a picture for each from the album; the model fills in the motion between. LTX-2.3 does this well; Wan 2.2 5B can't.
            • Keep going: pick a take, describe what happens next, and it's filmed from that take's last frame and joined on, so the join doesn't jump.

            Which model films it: the "Filming with" chip at the top right. TalkBuddy picks a model that can make each tab's kind of clip; click the chip to choose one yourself. See "Video Models."

            Shape and size: in Describe, pick a shape (Wide, Tall, Square, Classic or Cinema), then click it again for its sizes. Small is quickest, Standard is a good balance, and the biggest (HD for Wide and Tall, Large for the others) is sharpest. With a picture, the shape follows the picture and you only pick the size. Length is 2, 3 or 5 seconds (in Keep going, how much to add). Quality is Quick, Balanced or Best; models made to be quick, like LTX-2.3 distilled, always use their own few steps and say so instead.

            Describing the clip: under "What happens?", say how things look, then what happens, in order. One or two actions suit a few seconds. With prompt enhancement on, a sparkle note shows your words will be expanded first; see "Prompt Enhancement."

            Takes: each time you press "Film it," a new take appears on the right, so you can compare tries. Under the chosen take: Keep going, Last frame (start a new clip from its last frame), Enhance, "Reuse words" (put its description back in the box), "Save as MP4", show the file, or delete it (it goes to the Recycle Bin).

            Enhance makes a take twice or four times as big and paints in real new detail, frame by frame (fur, wood grain, fabric), with RelayVSR, the same files as the Lightbox's Enhance tab; its menu can get them with the online helper. Choose how much new detail too. The bigger clip becomes a new take with the same sound, and the old take stays as it is. It takes about a minute and a half for a 5-second 832 × 480 clip four times as big on a recent graphics card; press Stop to stop. Results go up to 4096 pixels across. An enhanced take can't be continued with Keep going (it's too big to film more of): continue the take it came from, then enhance that. The player shows big takes smaller; the file keeps every pixel.

            Save as MP4 makes a copy as an MP4 video, with its sound: the kind phones, chat apps and websites play. Choose where to save it (Videos to begin with). It's made with Windows' own video maker, takes a few seconds, and needs nothing extra (on Windows N editions, Microsoft's free Media Feature Pack adds it). Every take is saved in your album folder, as an animated picture (or, with sound, a .avi video), with its description beside it, and older clips in the album open as takes again.

            The player: play and pause, a frame back or forward, drag along the bar, loop, and 0.5×, 1× or 2× speed. Marks on the bar show where Keep going joined clips.

            Styles: video LoRAs from your styles folder, for Wan models. "Styles" opens "Blend in styles"; styles made for another model are listed under "Made for other models." Speed-up styles (such as lightx2v) film in a few steps instead of twenty.

            More: a seed (the same seed and words give the same clip), things to avoid (models made to be quick ignore them), and the clip's size, frames and frame rate.

            How long it takes: the estimate under "Film it" was measured on a 12 GB card. LTX-2.3 distilled films 3 seconds in about 40 seconds; Wan 2.2 5B takes about a minute for 3 seconds at Standard size, FastWan about half a minute. HD and 5-second clips take longer (Wan 2.2 5B in HD: about 3 minutes for 3 seconds), and the size menu shows each one's time. Older picture engines take two to three times as long to develop the frames; "Check for newer" on the online helper's Picture engine card gets a quicker one. Models not yet timed here say "a rough guess." If the graphics card runs short of memory, the studio tries once more by itself, then suggests a shorter or smaller clip.

            While a clip is made, the chat model rests (unless Settings, Pictures, "Pause the chat model while painting" is Never) and the Lightbox waits. Chat comes back with your next message, or when the studio closes. The studio is an ordinary window, so everything else stays usable.

            Sound: LTX-2.3 makes a soundtrack with the picture (rain, a meow, footsteps) when its sound VAE is in your VAE folder. The "Filming with" menu says "with sound" then, or offers "Get its sound file" (0.36 GB) when it's missing. Clips with sound are saved as .avi files, which play with sound in Windows' own video players too; silent clips stay .webp. In the studio, the speaker button beside the loop button mutes it or brings it back, and sound plays at 1x speed only (0.5x and 2x play the picture alone). Keep going joins the sound too, with silence for a part that had none.

            What it needs: the built-in picture engine (the online helper installs it) and a video model, with its helper files, in your video folder (a "Video" folder next to your picture models folder). If something is missing, the studio says what, right above the shapes, with Get buttons when the online helper is installed.
            """),

        ["Video Models"] = new("Video Models",
            """
            The Video Studio works with several kinds of video model. The "Filming with" chip at the top right of the studio shows which one films the current tab; its menu lists every model in your video folder with "Ready" or "Needs files," what it can make, and what it still needs. Click one to film with it.

            The ones that have been filmed with TalkBuddy:
            • LTX-2.3 distilled: the quick all-rounder, and the one that does every tab well on a 12 GB card, First and last included. It's made to be quick (always 8 steps), so there's no quality choice: 3 seconds take about 40 seconds once it's warmed up. It needs three helper files: Gemma 3 12B (its text reader; Gemma 4 doesn't work with it), its own distilled video VAE, and its distilled text connectors. A fourth, its sound VAE, adds sound.
            • Wan 2.2 TI2V 5B (about 5 GB): words or a picture, and Keep going, but not First and last. About a minute for 3 seconds at Standard size. It needs the Wan 2.2 VAE and the UMT5 text encoder. Wan styles (LoRAs) work with it.
            • FastWan 2.2 5B (about 4 to 10 GB): Wan 2.2 5B made quick, in 3 steps: about half a minute for 3 seconds at Standard size. It uses the same helper files. TalkBuddy knows it by "fastwan" in its file name, or by FastVideo's own download (diffusion_pytorch_model.safetensors).

            Recognised, but not tried with TalkBuddy yet (their time estimates say "a rough guess"):
            • Wan 2.1 and 2.2 14B: bigger and slower, in several kinds (words only, from a picture, first and last). Wan 2.2 14B comes as a pair of files (high noise and low noise); keep both in the folder.
            • LTX-2.3 dev and LTX-2.5: LTX's full versions, slower. LTX-2.5's files need a free Hugging Face sign-in, so the helper can't fetch them for you.
            • HunyuanVideo 1.5 and LingBot-Video.

            Files that can't film, such as Wan VACE, speech-to-video, an upscaler, one half of a pair, or a VAE in the wrong folder, are listed under "Also in the folder" in the model menu, with the reason.

            Getting the helper files: when the online helper is installed (and "Stay completely offline" is off), each model that needs files has a Get button, and the banner above the shapes offers to get the missing files too. It opens the helper with a downloader ready for each file; nothing downloads until you press Download. Come back to the studio and it finds them by itself. The video models themselves come from the helper's Browse or Link (see "Downloading Models").

            "Bring to life" under a Lightbox picture opens the Video Studio on "From a picture" with that picture, with whichever model you choose.
            """),

        ["Bring to Life"] = new("Bring to Life",
            """
            "Bring to life" turns a picture into a short moving clip. Click it under any finished picture in the Lightbox (or open a picture from your album there first), and the Video Studio opens on "From a picture" with that picture as the start.

            Describe what should happen ("the fox wakes up, stretches and looks around while snow falls"), choose a length and size, and press "Film it." The clip plays when it's done, is saved in your album, and can be kept going, filmed again as another take, or saved as an MP4. See "Video Studio" for everything it can do, and "Video Models" for what to download.
            """),

        // ── Settings ────────────────────────────────────────────────────────

        ["Themes and Text Size"] = new("Themes and Text Size",
            """
            Settings, "Look and feel":

            Theme: Hearth (the warm default), Dark, Banana, Boujee, Cyberpunk, Opulent, High contrast and Obsidian. The theme changes as you pick it so you can try it; Save keeps it, and Cancel puts the old one back.

            Text size: Small, Medium or Large, for the conversation.

            Gentle animations: the orb breathes and pulses while it thinks. Turn this off for a completely still screen.

            Welcome screen: shows the welcome screen when TalkBuddy starts.

            For easier reading, try High contrast with Large text. The Gentle Guide soul answers in plain, simple language.
            """),

        ["Simple View"] = new("Simple View",
            """
            Simple view hides the journal and the model choice, leaving just the conversation. It's handy when sharing TalkBuddy with someone who doesn't need the extra controls.

            Turn it on or off from the More menu ("Simple view" or "Full view"). TalkBuddy remembers which you used last. The soul, the chat and "What I remember" all keep working. Opening the journal (/journal) switches back to Full view.
            """),

        ["Chat Engines"] = new("Chat Engines",
            """
            Settings, Chat, "Chat engine" chooses what runs your chat model. Everything stays on this computer.

            • "Built-in engine (new)": runs llama.cpp beside TalkBuddy. Newer models and quicker replies in long chats. The online helper installs and updates it, and Settings shows whether it's installed. Recommended.
            • Classic engine: runs inside TalkBuddy itself, with nothing extra to install, for computers that never go online. It uses an NVIDIA graphics card when NVIDIA's runtime files are present: the helper's "Graphics card for the classic engines" installs them, and the built-in engines bring their own.
            • Ollama: talk through Ollama if you already use it.
            • Your own llama.cpp server: for a server you start yourself.

            Tools work with every engine. If a model won't run on one engine, another may manage it. The built-in engine usually supports new model families first.
            """),

        ["Graphics Card Settings"] = new("Graphics Card Settings",
            """
            Settings, Chat, "Choose the graphics settings for me" is on by default: TalkBuddy reads each model's size, checks your graphics card (or cards) and decides how much of the model goes on the card and how much stays in main memory. The line under it says what it found.

            Turn it off to choose yourself: "Processor only," "Shared" (with "Layers on the graphics card" to set how much goes on the card), or "Graphics card." Changes apply the next time a model loads.

            The model picker's Fits, Shared, Processor and Too big labels use the same reckoning. These are estimates: other programs on the card, games especially, change what actually fits.
            """),

        ["Staying Offline"] = new("Staying Offline",
            """
            TalkBuddy has no internet code at all. Chat, pictures, video, souls and everything else work with no connection.

            The online helper is a separate program for the things that do need the internet: downloading models and helper files, installing the engines and voice files, and setting up Ollama.

            To keep TalkBuddy completely offline: Settings, "Privacy and help," turn on "Stay completely offline," then Save. The Online helper disappears from the More menu, the Get buttons in the Lightbox and the Video Studio go away, and the empty-screen card only offers "I already have a model file." Turn it off again any time.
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
            • "What's 1250 divided by 12?" or "What's the date today?"

            While it works, small notes in the chat show each step, like "read_file: notes.txt."

            Everything stays inside the workspace folder; TalkBuddy can't touch anything outside it. It asks before changing files if you want it to, and always asks before deleting or opening a file ("Allow" or "Don't allow"). Deleted files go to the Recycle Bin.

            There are 18 tools in all: reading, writing, moving and searching files, reading PDF and Word documents, a calculator, the date and time, and keeping notes in "What I remember." Smaller models get fewer, simpler tools so they don't get confused. Tools work with every chat engine; models made for tool use do best.
            """),

        ["Setting Up Agent Tools"] = new("Setting Up Agent Tools",
            """
            1. Settings, Tools: turn on "Allow tools."
            2. "Workspace folder": choose a folder, such as a new "TalkBuddy Workspace" folder in Documents. This is the only folder Tools can see.
            3. "Ask me before changing files": recommended. You'll approve each change.
            4. Save.

            The Tools pill at the top of the chat turns them on and off any time; it says "Tools on" and glows while they're on.

            "How many tools" is Automatic by default, sized to the model: Basic (8 tools) for small models, Standard (13) for mid-sized ones, Full (18) for big ones. Choose one yourself, or "Every tool for every model (advanced)" to remove the limit.

            Try asking "What files are in my workspace?"
            """),

        // ── Online helper ───────────────────────────────────────────────────

        ["The Online Helper"] = new("The Online Helper",
            """
            The online helper is the only part of TalkBuddy that uses the internet. Open it from the More menu ("Online helper"). Close it and TalkBuddy keeps working offline.

            What it does:
            • Get started: the engine and a first model to talk with. It can also check for a newer engine.
            • Find and download models: browse Hugging Face and Civitai, or paste a download link.
            • Engine and llama.cpp server: install the built-in chat engine, or run your own llama.cpp server.
            • Picture engine: install the built-in picture engine (it makes pictures and video), or check for a newer one.
            • Voice: the speaking and listening files, so you can talk with TalkBuddy, plus the accurate listening model if you'd like it.
            • Graphics card for the classic engines: NVIDIA's runtime files, so the classic engines can use your card (shown only with an NVIDIA card).
            • Ollama: install it and pull a model, if you prefer Ollama.
            • Updates: tells you when a newer TalkBuddy is out and opens its download page. It never installs anything by itself.

            TalkBuddy can also open the helper straight to files it needs: the Get buttons in the Lightbox and the Video Studio open one downloader for each file, already filled in, saying what the file is for and how big it is. Nothing starts until you press Download, and the button becomes Close when it's done.

            Downloads land in your TalkBuddy folders, and TalkBuddy picks them up by itself.
            """),

        ["Downloading Models"] = new("Downloading Models",
            """
            In the online helper:

            The starter list ("Get started") suggests a few chat models with a note on how each fits your computer. A model's Download button opens the downloader with everything filled in; press Download there.

            "Browse" opens a browser limited to model sites (Hugging Face and Civitai), with a watchlist for models you're eyeing. Click a model file's download link and the helper's downloader takes over, showing progress, speed and time left. (Browse needs Microsoft WebView2; the helper offers to get it, or you can paste a link instead.)

            "Link" downloads from a link you paste.

            The downloader guesses what kind of file it is (chat model, picture model, video model, style (LoRA), VAE or text encoder) from its name, and shows where it will be saved; you can change the kind. Video models go to the "Video" folder next to your picture models folder, and styles to your styles folder (Settings, Pictures, "Extras (optional)"). Links that don't show a file name, like Civitai's, are checked once the file is in: a style goes to your styles folder by itself, unless you chose the kind yourself.

            What to look for:
            • Chat models: .gguf files, ideally Q4_K_M or Q5_K_M.
            • Big models often come in parts (name-00001-of-00003.gguf, or name.gguf.part1of2). Download any one part and the helper fetches all of them into one folder, skipping parts you already have. Parts named ".part1of2" are joined into one file afterwards.
            • Picture models: .safetensors or .gguf. On Civitai, look for "Checkpoint."

            For safety, the helper only downloads secure (https) links, checks that each file really is the kind it claims to be, refuses programs, and warns about older .ckpt, .pt and .pth files, which can carry code. If a site sends a web page instead of the file, you may need to sign in there first.
            """),

        ["Ollama and Your Own Server"] = new("Ollama and Your Own Server",
            """
            You don't need either: the built-in engine covers everything. They're here if you already use them.

            Ollama: in the online helper, the Ollama card checks whether it's installed, starts it, and can pull a starter model. Then in TalkBuddy: Settings, Chat, "Chat engine," choose Ollama, and type the model's name under "Ollama model name."

            Your own llama.cpp server: start llama-server yourself (the helper's "Engine and llama.cpp server" window can install and run one), then choose "Your own llama.cpp server" in Settings. TalkBuddy talks to it at the address you give.

            For graphics card speed, llama-server needs NVIDIA's runtime files (cudart, cublas, cublasLt) in its own folder. The helper's installer includes them.
            """),

        // ── Troubleshooting ─────────────────────────────────────────────────

        ["Model Won't Load"] = new("Model Won't Load",
            """
            TalkBuddy explains what went wrong in plain words, sometimes with a button to try another way ("Use the built-in engine" or "Try on the processor"). The usual causes:

            Too big for this computer
            The model picker says "Too big," or loading runs out of memory. Choose a smaller model or a smaller packing (Q4 instead of Q8).

            Not a chat model
            Chat models are .gguf files. A .safetensors file is usually a picture model; open it in the Lightbox instead.

            A part is missing
            A model in several parts needs all of them in one folder. TalkBuddy says how many parts are missing.

            A broken or unfinished download
            Delete the file and download it again.

            The file moved
            Click the refresh button beside the model at the top ("Look for new models"), and check your folders in Settings, Chat.

            A new model family
            Very new models may need a newer engine. The online helper updates the built-in engine; the classic engine catches up more slowly.

            If TalkBuddy closed while the classic engine was loading a model, it doesn't load a model by itself next time, and says which one it was.
            """),

        ["Slow Replies"] = new("Slow Replies",
            """
            • Check the model picker. "Shared" and "Processor" models run partly or fully off the graphics card and are slower; a "Fits" model is fastest.
            • Use the built-in engine (Settings, Chat). It's much quicker in long chats.
            • Games and other programs on the graphics card leave less room for the model. Closing them helps.
            • Thinking models take time to think before the first word appears. The Thinking pill shows they're working.
            • A smaller model or packing (Q4_K_M) is faster.
            • Right after a picture or a video, the chat model may need a moment to come back.

            Pictures slow? Use a smaller size or fewer steps while trying ideas, or a fast model such as Z-Image Turbo or FLUX.2 klein.

            Videos slow? LTX-2.3 distilled is much quicker than Wan, and shorter or smaller clips are much quicker than HD or 5 seconds.

            Looks stuck? Click Stop or press Esc. Loading a big model the first time can take a minute. If nothing changes, close and reopen TalkBuddy; your conversations are saved.
            """),

        ["I Ran Out of Room"] = new("I Ran Out of Room",
            """
            Sometimes a thinking model uses up its conversation memory before it finishes thinking, so no answer comes. Its thoughts so far stay in the Thinking pill, and TalkBuddy says the model finished without a reply. (On the classic engine the note reads "I was still thinking when I ran out of room.")

            What helps:
            • Click "try again." Thinking models think for different lengths each time.
            • Make sure Settings, Chat, "Memory for a conversation" is on Automatic, or raise the slider.
            • Start a new conversation. A long conversation uses up memory too.
            • Ask a simpler, more specific question.
            """),

        ["Picture or Video Failed"] = new("Picture or Video Failed",
            """
            Read the message first; it usually names what's missing.

            Missing helper files
            Newer models need a matching text encoder and VAE. Under "What it needs" (Lightbox) or in the "Filming with" menu (Video Studio), TalkBuddy shows what it picked, what's missing, and what a wrong file really is. With the online helper installed, "Get it" (or Get in the Video Studio) fetches the right one.

            Out of graphics memory
            Pictures: turn on "Low VRAM" under "Painting with," choose a smaller size, or set "Pause the chat model while painting" to Always. Videos: the studio already tries once more by itself; choose a shorter or smaller clip, and close games or other programs using the graphics card.

            A plain grey, black or noisy picture
            Usually the wrong VAE or encoder for the model, or an fp8 build that doesn't suit it. Click "Best settings for this model," check "What it needs," or try the model's recommended VAE.

            Instruct does nothing useful
            Instruct needs an edit model such as Qwen-Image-Edit, FLUX Kontext, FLUX.2 or FLUX.3 Klein.

            The Video Studio won't film
            Check the "Filming with" menu: a model marked "Needs files" says which, and "Also in the folder" explains files that can't film at all. LTX-2.3 needs Gemma 3 12B; a Gemma 4 file won't work with it.

            Errors in the Lightbox end with where the full log is; see "Health Check and Logs."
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
            Health check: Settings, "Privacy and help," "Health check," then "Run check." The "Setup check" window looks at your chat models, Ollama, Tools and picture models, and says what to fix, with buttons to open the right folder or Settings.

            Logs: TalkBuddy writes notes about what happened to %AppData%\TalkBuddy (type that into File Explorer's address bar):
            • engine.log: the built-in chat engine, including which settings it chose and why.
            • picture-engine.log: the built-in picture engine, for pictures and for the Video Studio.
            • imagegen.log: the classic picture engine.
            • browser.log: the online helper's browser.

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
